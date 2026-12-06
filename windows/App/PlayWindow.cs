using System.Net.NetworkInformation;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using XboxRemoteLAN.Core;

namespace XboxRemoteLAN;

public partial class MainWindow
{
    private sealed class VideoRetransmissionsOnlyException()
        : TimeoutException("Vídeo · todos los paquetes recibidos fueron retransmisiones RTX.");

    private readonly DispatcherTimer controllerTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private bool session, playing, dialog, inputReady, sentInput, testRequested;
    private uint sequence;
    private double inputClockStart;
    private StreamResolution? requestedResolution;
    private string? consoleNotice;
    private LanSpeedTest? speedTest;
    private EncodedVideoPipe? encodedVideo;
    private int encodedConnectionVersion;

    private async void ConnectClick(object sender, RoutedEventArgs e) => await StartSessionAsync(false);

    private async void TestClick(object sender, RoutedEventArgs e)
    {
        if (session && testRequested)
        {
            InterruptTest("Prueba de velocidad cancelada.");
            UpdateButtons();
        }
        else if (session)
            BeginSpeedTest();
        else
            await StartSessionAsync(true);
    }

    private void BeginSpeedTest()
    {
        speedTest = null;
        testRequested = true;
        TestStatus.Text = "Prueba de velocidad · esperando vídeo y contadores…";
        UpdateButtons();
    }

    private async Task StartSessionAsync(bool test)
    {
        if (Consoles.SelectedItem is not XboxConsole console || Resolution.SelectedItem is not StreamResolution resolution)
            return;
        string address = Address.Text.Trim();
        if (address.Length != 0 && !LanRoute.IsPrivateAddress(address))
        {
            Status.Text = "Introduce una IPv4 privada válida o deja el campo vacío.";
            return;
        }
        RememberAddress();
        var route = new LanRoute(address.Length == 0 ? null : address);
        await RunAsync("Juego remoto", async token =>
        {
            if (!mediaReady || media.Failed)
                await RecoverMediaAsync();
            token.ThrowIfCancellationRequested();
            if (await StreamAsync(console, resolution, route, test, false, token))
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token);
                Resolution.SelectedItem = resolution;
                await StreamAsync(console, resolution, route, test, true, token);
            }
        });
    }

    private async Task<bool> StreamAsync(XboxConsole console, StreamResolution resolution, LanRoute route,
        bool test, bool h264Only, CancellationToken token)
    {
        session = true;
        if (Environment.GetEnvironmentVariable("XBOX_REMOTE_LAN_ENCODED_VIDEO") == "1")
        {
            encodedVideo = new EncodedVideoPipe();
            encodedConnectionVersion = 0;
        }
        ShowFrameStats(null, null, null);
        UpdateVideoHud();
        requestedResolution = resolution;
        consoleNotice = null;
        sequence = 0;
        Metrics.Text = TestStatus.Text = "";
        if (test)
            BeginSpeedTest();
        SessionApi? api = null;
        using var keepRunning = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task? keepalive = null;
        bool retry = false, cleanupConfirmed = true;
        string stage = "Cuenta Xbox";
        try
        {
            if (route.ManualAddress is { } address)
                _ = ProbeAsync(address, token);
            api = new SessionApi(await account.HomeAsync(token));
            stage = "Preparación";
            await OpenProvisionedSessionAsync(api, console.Id, token);
            var configuration = await api.ConfigurationAsync(token);
            await TryKeepaliveAsync(api, token);
            keepalive = KeepaliveAsync(api, keepRunning.Token);
            stage = "Ruta LAN";
            Status.Text = h264Only ? "Reintentando vídeo con H.264 sin RTX…" : "Preparando la oferta de audio y vídeo…";
            inputClockStart = clock.Elapsed.TotalMilliseconds;
            var offer = (await media.CallAsync("offer", new
            {
                resolution = requestedResolution,
                manual = route.ManualAddress,
                exportEncoded = encodedVideo is not null,
                h264Only
            }, token)).GetString()!;
            Status.Text = "Esperando la respuesta SDP de la Xbox…";
            var answer = await api.SdpAsync(offer, token);
            await media.CallAsync("answer", route.FilterAnswer(answer), token);
            Status.Text = "Intercambiando candidatos ICE por LAN…";
            var local = await media.CallAsync("candidates", null, token);
            var response = await api.IceAsync(local, token);
            var remote = route.Candidates(response, SessionApi.Endpoints(configuration), answer);
            await media.CallAsync("remote", remote, token);
            await MonitorAsync(route, keepalive, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Status.Text = consoleNotice ?? "Sesión finalizada.";
        }
        catch (VideoRetransmissionsOnlyException) when (!h264Only && !token.IsCancellationRequested)
        {
            retry = true;
            Status.Text = "Vídeo · solo llegaron retransmisiones RTX. Cerrando para reintentar…";
        }
        catch (Exception ex) { Status.Text = consoleNotice ?? $"{stage} · {Describe(ex)}"; }
        finally
        {
            keepRunning.Cancel();
            try
            {
                InterruptTest("La sesión terminó durante la medición.");
                SendNeutral();
            }
            finally
            {
                controllerTimer.Stop();
                ControllerStatus.Text = "";
                inputReady = playing = false;
                cleanupConfirmed = await CloseStreamAsync(api, keepalive);
            }
        }
        return retry && cleanupConfirmed && !token.IsCancellationRequested;
    }

    private async Task<bool> CloseStreamAsync(SessionApi? api, Task? keepalive)
    {
        bool cleanupConfirmed = true;
        Task frameStop = StopFrameGenerationAsync();
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await media.CallAsync("close", null, deadline.Token);
        }
        catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"Local playback cleanup failed ({ex.GetType().Name})."); }
        finally
        {
            if (keepalive is not null)
            {
                try { await keepalive; }
                catch (Exception) { }
            }
            if (closing)
                Status.Text = "Cerrando la sesión en Xbox…";
            if (api is not null)
            {
                try { await api.CloseAsync(); }
                catch (Exception ex)
                {
                    cleanupConfirmed = false;
                    Metrics.Text = $"Cierre de Xbox pendiente · {Describe(ex)}";
                }
            }
            try
            {
                // Release Xbox before waiting on any pending GPU work.
                try { await frameStop; }
                catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"FG cleanup failed ({ex.GetType().Name})."); }
                if (encodedVideo is { } output)
                {
                    encodedVideo = null;
                    await output.DisposeAsync();
                }
            }
            finally
            {
                session = false;
                UpdateVideoHud();
                if (fullscreen)
                    ToggleFullscreen();
                Resolution.SelectedItem = StreamResolution.Maximum;
            }
        }
        return cleanupConfirmed;
    }

    private async Task OpenProvisionedSessionAsync(SessionApi api, string consoleId, CancellationToken token)
    {
        Status.Text = "Solicitando sesión a Xbox…";
        await api.OpenAsync(consoleId, token);
        try
        {
            await api.ProvisionAsync(account, state => Status.Text = $"Preparando la Xbox · {state}", token);
        }
        catch (ProvisioningTimeoutException) when (!token.IsCancellationRequested)
        {
            Status.Text = "Xbox agotó la espera · cerrando la sesión antes de reintentar…";
            await api.CloseAsync();
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            Status.Text = "Solicitando otra sesión a Xbox…";
            await api.OpenAsync(consoleId, token);
            await api.ProvisionAsync(account, state => Status.Text = $"Preparando la Xbox · reintento · {state}", token);
        }
    }

    private async Task MonitorAsync(LanRoute route, Task keepalive, CancellationToken token)
    {
        double lastRoute = clock.Elapsed.TotalSeconds;
        double nextGpuSample = lastRoute;
        double? videoWait = null;
        bool videoRecoveryRequested = false;
        bool hasPlayed = false;
        LinkSample? previous = null;
        FrameSample? previousFrames = null;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (keepalive.IsFaulted)
                await keepalive;
            var stats = await media.CallAsync("stats", null, token);
            double now = clock.Elapsed.TotalSeconds;
            if (stats.ValueKind == JsonValueKind.Object && XboxAccount.ReadString(stats, "address") is { } selected &&
                route.Allows(selected, XboxAccount.ReadString(stats, "type") ?? "",
                    XboxAccount.ReadString(stats, "protocol") ?? ""))
            {
                lastRoute = now;
                if (stats.GetProperty("playing").GetBoolean())
                {
                    playing = hasPlayed = true;
                    videoWidth = stats.GetProperty("width").GetInt32();
                    videoHeight = stats.GetProperty("height").GetInt32();
                    if (videoEffects is { } effects && (videoWidth != effects.Width || videoHeight != effects.Height))
                        await StopFrameGenerationAsync();
                    videoWait = null;
                    videoRecoveryRequested = false;
                    controllerTimer.Start();
                    Status.Text = $"Juego remoto · ruta LAN directa a {selected}";
                    var sample = new LinkSample(stats.GetProperty("pair").GetString()!, selected,
                        now, Counter(stats, "received"), Counter(stats, "sent"),
                        Number(stats, "rtt") * 1000, Number(stats, "capacity"));
                    var activity = sample.Since(previous);
                    var frames = new FrameSample(now, Counter(stats, "framesReceived"), Counter(stats, "presentedFrames"));
                    var rates = frames.Since(previous?.PairId == sample.PairId ? previousFrames : null);
                    ShowFrameStats(rates.Incoming, rates.Presented, activity.PingMs);
                    if (hudEnabled && now >= nextGpuSample)
                    {
                        nextGpuSample = now + 1;
                        _ = RefreshGpuStatsAsync();
                    }
                    UpdateEncodedOutput();
                    previousFrames = frames;
                    Metrics.Text = $"Recibido {stats.GetProperty("width")} × {stats.GetProperty("height")} · {PingLabel(activity.PingMs)} · ↓ {Rate(activity.Download)} · ↑ {Rate(activity.Upload)}";
                    Measure(sample);
                    previous = sample;
                }
                else
                {
                    await StopFrameGenerationAsync();
                    LoseRoute();
                    previous = null;
                    previousFrames = null;
                    ShowFrameStats(null, null, Number(stats, "rtt") * 1000);
                    videoWait ??= now;
                    Status.Text = $"Ruta UDP directa verificada a {selected} · esperando fotogramas…";
                    Metrics.Text = VideoDiagnostics(stats);
                    if (!videoRecoveryRequested && now - videoWait >= 6 &&
                        stats.TryGetProperty("authorized", out var authorized) && authorized.ValueKind == JsonValueKind.True)
                    {
                        videoRecoveryRequested = (await media.CallAsync("recoverVideo", null, token)).ValueKind == JsonValueKind.True;
                    }
                    if (now - videoWait > 25)
                    {
                        ulong packets = Counter(stats, "videoPackets") ?? 0;
                        if (!hasPlayed && packets > 0 && Counter(stats, "videoRetransmissions") == packets)
                            throw new VideoRetransmissionsOnlyException();
                        throw new TimeoutException((Counter(stats, "videoPackets") ?? 0) > 0
                            ? "Vídeo · llegaron paquetes RTP, pero no se pudo decodificar vídeo."
                            : "Vídeo · no llegaron paquetes RTP.");
                    }
                }
            }
            else
            {
                await StopFrameGenerationAsync();
                LoseRoute();
                previous = null;
                previousFrames = null;
                ShowFrameStats(null, null, null);
                videoWait = null;
                videoRecoveryRequested = false;
                if (now - lastRoute > (hasPlayed ? 10 : 25))
                    throw new TimeoutException("No se pudo verificar la ruta directa a la Xbox.");
            }
            UpdateButtons();
            await Task.Delay(500, token);
        }
    }

    private void UpdateEncodedOutput()
    {
        if (encodedVideo is not { } output)
            return;
        int version = output.ConnectionVersion;
        if (version != encodedConnectionVersion)
        {
            encodedConnectionVersion = version;
            output.RequireKey();
            media.Send("exportEncoded", false);
        }
        media.Send("exportEncoded", output.Connected);
    }

    private static string VideoDiagnostics(JsonElement stats)
    {
        string Read(string key) => XboxAccount.ReadString(stats, key) ?? "—";
        bool ack = stats.TryGetProperty("acknowledged", out var value) && value.ValueKind == JsonValueKind.True;
        string packets = $"RTP {Counter(stats, "videoPackets") ?? 0} · pérdida {ReadSigned("videoLost")} · retransmisiones {ReadSigned("videoRetransmissions")}";
        string frames = $"Fotogramas completos {Counter(stats, "framesReceived") ?? 0} · decodificados {Counter(stats, "framesDecoded") ?? 0} · clave {ReadSigned("videoKeyframes")}";
        return $"DTLS {Read("dtls")} · SCTP {Read("sctp")} · saludo {(ack ? "OK" : "pendiente")} · " +
            $"SDP {Read("negotiatedVideo")} · códec recibido {Read("codec")} · {packets} · {frames} · PLI {ReadSigned("videoPli")} · NACK {ReadSigned("videoNack")}";

        string ReadSigned(string key) =>
            stats.TryGetProperty(key, out var number) && number.TryGetInt64(out long value) ? value.ToString() : "—";
    }

    private static async Task KeepaliveAsync(SessionApi api, CancellationToken token)
    {
        using var interval = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await interval.WaitForNextTickAsync(token))
            await TryKeepaliveAsync(api, token);
    }

    private static async Task TryKeepaliveAsync(SessionApi api, CancellationToken token)
    {
        try { await api.KeepaliveAsync(token); }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is System.Net.Http.HttpRequestException or TaskCanceledException)
        {
            System.Diagnostics.Trace.TraceWarning("Xbox keepalive failed.");
        }
    }

    private async Task ProbeAsync(string address, CancellationToken token)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(address, TimeSpan.FromSeconds(2), cancellationToken: token);
            if (!playing && !token.IsCancellationRequested)
                Metrics.Text = "Ping previo · " + PingLabel(reply.Status == IPStatus.Success ? reply.RoundtripTime : null);
        }
        catch (Exception ex) when (ex is PingException or OperationCanceledException) { }
    }

    private void Measure(LinkSample sample)
    {
        if (!testRequested)
            return;
        if (speedTest is null && sample.Received is null)
            return;
        if (speedTest is null)
        {
            speedTest = new(sample);
            TestStatus.Text = "Midiendo tráfico durante 10 segundos…";
            return;
        }
        if (!speedTest.Add(sample))
        {
            InterruptTest("Cambió la ruta o se reiniciaron los contadores.");
            return;
        }
        if (speedTest.Result is not { } result)
            return;
        TestStatus.Text = $"Prueba · ↓ media {Rate(result.Average.Download)} · ↑ media {Rate(result.Average.Upload)} · pico ↓ {Rate(result.PeakDownload)} · {PingLabel(result.Average.PingMs)}";
        if (result.EstimatedDownload is { } capacity)
            TestStatus.Text += $" · capacidad estimada ↓ {Rate(capacity)}";
        testRequested = false;
        speedTest = null;
    }

    private void InterruptTest(string message)
    {
        if (!testRequested)
            return;
        TestStatus.Text = message;
        testRequested = false;
        speedTest = null;
    }

    private void LoseRoute()
    {
        if (encodedVideo is { } output)
        {
            media.Send("exportEncoded", false);
            output.RequireKey();
        }
        if (playing)
        {
            SendNeutral();
            InterruptTest("Se perdió la ruta LAN durante la prueba.");
            Metrics.Text = "";
        }
        playing = false;
        Status.Text = "Comprobando la ruta LAN…";
    }

    private void OnMediaEvent(string name, JsonElement data)
    {
        if (!session || operation?.IsCancellationRequested != false)
            return;
        switch (name)
        {
            case "inputReady":
                inputReady = true;
                media.Send("input", Convert.ToBase64String(InputPacket.Metadata(InputTimestamp)));
                break;
            case "routeLost":
                LoseRoute();
                UpdateButtons();
                break;
            case "disconnected":
                consoleNotice = "Xbox cerró la sesión.";
                operation.Cancel();
                break;
            case "dialog":
                _ = Dispatcher.InvokeAsync(() => ShowConsoleDialog(data));
                break;
            case "encodedFrame" when playing && encodedVideo is { Connected: true } output:
                if (data.TryGetProperty("timestamp", out var timestamp) && timestamp.TryGetUInt32(out uint rtpTimestamp) &&
                    data.TryGetProperty("key", out var key) && XboxAccount.ReadString(data, "payload") is { } frame)
                    output.Push(rtpTimestamp, key.ValueKind == JsonValueKind.True, frame);
                break;
            case "fgFrame":
                QueueFrameGeneration(data);
                break;
            case "fgFailed":
                if (videoEffects is { } failed && data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("id", out var failedId) && failedId.TryGetInt32(out int effectId) && effectId == failed.Id)
                    _ = StopFrameGenerationAsync();
                break;
        }
    }

    private void ShowConsoleDialog(JsonElement data)
    {
        if (dialog || !session || operation?.IsCancellationRequested != false ||
            !data.TryGetProperty("content", out var content))
            return;
        dialog = true;
        SendNeutral();
        try
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 16, 0, 0) };
            var panel = new StackPanel { Margin = new(18) };
            panel.Children.Add(new TextBlock
            {
                Text = XboxAccount.ReadString(content, "ContentText") ?? "", TextWrapping = TextWrapping.Wrap, MaxWidth = 500
            });
            panel.Children.Add(buttons);
            var window = new Window
            {
                Owner = this, Title = XboxAccount.ReadString(content, "TitleText") ?? "Xbox",
                Content = panel, SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            int result = 0;
            int index = 0;
            for (int number = 1; number <= 3; number++)
            {
                string? label = XboxAccount.ReadString(content, $"CommandLabel{number}");
                if (string.IsNullOrEmpty(label))
                    continue;
                int choice = index++;
                var button = new Button { Content = label, Padding = new(8, 4, 8, 4), Margin = new(0, 0, 8, 0) };
                button.Click += (_, _) => { result = choice; window.Close(); };
                buttons.Children.Add(button);
            }
            if (buttons.Children.Count == 0)
            {
                var accept = new Button { Content = "Aceptar", Padding = new(8, 4, 8, 4) };
                accept.Click += (_, _) => window.Close();
                buttons.Children.Add(accept);
            }
            window.ShowDialog();
            media.Send("dialog", new { id = XboxAccount.ReadString(data, "id"), button = result });
        }
        finally { dialog = false; }
    }

    private void ControllerTick()
    {
        if (!playing || !inputReady || !IsActive || dialog)
        {
            SendNeutral();
            SetControllerStatus(playing ? "Mando · pausado" : "");
            return;
        }
        try
        {
            if (!Controller.TryRead(out var frame))
            {
                SendNeutral();
                SetControllerStatus("Mando · Windows no detecta un mando conectado");
                return;
            }
            SetControllerStatus(frame == default ? "Mando · conectado" : "Mando · entrada detectada");
            SendFrame(frame);
            sentInput = true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or ArgumentOutOfRangeException)
        {
            SendNeutral();
            SetControllerStatus("Mando · esperando reconexión");
        }
    }

    private void SetControllerStatus(string text)
    {
        if (ControllerStatus.Text != text)
            ControllerStatus.Text = text;
    }

    private void SendNeutral()
    {
        if (!inputReady || !sentInput)
            return;
        sentInput = false;
        SendFrame(default);
    }

    private double InputTimestamp => clock.Elapsed.TotalMilliseconds - inputClockStart;

    private void SendFrame(GamepadFrame frame) => media.Send("input",
        Convert.ToBase64String(InputPacket.Report(++sequence, InputTimestamp, frame)));

    private void OnDeactivated(object? sender, EventArgs e) => SendNeutral();
    private void StopClick(object sender, RoutedEventArgs e) => operation?.Cancel();

    private void ResolutionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (session && Resolution.SelectedItem is StreamResolution resolution)
        {
            requestedResolution = resolution;
            media.Send("resolution", resolution);
        }
    }

    private static ulong? Counter(JsonElement value, string name) =>
        value.TryGetProperty(name, out var field) && field.TryGetUInt64(out ulong number) ? number : null;
    private static double? Number(JsonElement value, string name) =>
        value.TryGetProperty(name, out var field) && field.TryGetDouble(out double number) &&
        double.IsFinite(number) && number >= 0 ? number : null;
    private static string Rate(double? bits) => bits is { } value ? $"{value / 1_000_000:0.00} Mb/s" : "—";
    private static string PingLabel(double? ping) => ping is { } value ? $"Ping {value:0.0} ms" : "Ping —";
}
