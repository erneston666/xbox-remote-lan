using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using XboxRemoteLAN.Core;

namespace XboxRemoteLAN;

internal sealed class SessionRequestException(string message, HttpStatusCode status)
    : HttpRequestException(message, null, status);

internal sealed class ProvisioningTimeoutException(string message) : TimeoutException(message);

internal sealed class SessionApi(HomeAccess access)
{
    private string? path;
    private SessionLease? lease;

    public Task RecoverAsync(CancellationToken cancellation) =>
        SessionLease.RecoverAsync(access.Origin, DeleteAsync, cancellation);

    public async Task OpenAsync(string consoleId, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        await RecoverAsync(cancellation);
        var response = await RequestAsync(HttpMethod.Post, "/v5/sessions/home/play", new
        {
            clientSessionId = "", titleId = "", systemUpdateGroup = "",
            settings = new
            {
                nanoVersion = "V3;WebrtcTransport.dll", enableOptionalDataCollection = false,
                enableTextToSpeech = false, highContrast = 0,
                locale = System.Globalization.CultureInfo.CurrentUICulture.Name is { Length: > 0 } locale
                    ? locale : "en-US",
                useIceConnection = false, timezoneOffsetMinutes = (int)DateTimeOffset.Now.Offset.TotalMinutes,
                sdkType = "web", osName = SessionProtocol.ClientOs
            },
            serverId = consoleId, fallbackRegionNames = Array.Empty<string>()
        }, CancellationToken.None);
        string? returned = XboxAccount.ReadString(response, "sessionPath");
        if (!SessionProtocol.IsHomePath(returned))
            throw new InvalidDataException("Ruta de sesión Xbox inválida.");
        path = "/" + returned;
        try { lease = await SessionLease.CreateAsync(access.Origin, returned!); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            System.Diagnostics.Trace.TraceWarning("Xbox cleanup record could not be saved.");
        }
        cancellation.ThrowIfCancellationRequested();
    }

    public async Task ProvisionAsync(XboxAccount account, Action<string> progress, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(75));
        string state = "Unknown";
        try
        {
            await WaitForProvisionedAsync(account, value => { state = value; progress(value); }, deadline.Token);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new ProvisioningTimeoutException($"Xbox agotó el tiempo de preparación (último estado: {state}).");
        }
    }

    private async Task WaitForProvisionedAsync(XboxAccount account, Action<string> progress, CancellationToken cancellation)
    {
        bool sent = false;
        string? previous = null;
        while (true)
        {
            var response = await CallAsync(HttpMethod.Get, "/state", null, cancellation);
            if (response.ValueKind != JsonValueKind.Object)
            {
                await Task.Delay(1000, cancellation);
                continue;
            }
            string state = SessionProtocol.Diagnostic(XboxAccount.ReadString(response, "state")) ?? "Unknown";
            if (state != previous)
                progress(state);
            previous = state;
            if (state == "Provisioned")
                return;
            if (state == "Failed")
            {
                var details = response.TryGetProperty("errorDetails", out var error) ? error : default;
                string? code = DiagnosticCode(details, "code") ?? DiagnosticCode(details, "errorCode");
                string? agentStage = ProvisioningAgentStage(details);
                string diagnostic = string.Join(" · ", new[] { code, agentStage }.OfType<string>());
                if (code == "ProvisioningTimedOut" || agentStage == "WaitingForServerToRegister")
                    throw new ProvisioningTimeoutException($"Xbox agotó el tiempo de preparación ({diagnostic}).");
                throw new InvalidOperationException(diagnostic.Length == 0
                    ? "Xbox rechazó la sesión." : $"Xbox rechazó la sesión ({diagnostic}).");
            }
            if (state == "ReadyToConnect" && !sent)
            {
                var userToken = await account.TransferAsync(cancellation);
                await CallAsync(HttpMethod.Post, "/connect", new { userToken }, cancellation);
                sent = true;
                progress("Transferencia confirmada");
            }
            await Task.Delay(1000, cancellation);
        }
    }

    private static string? ProvisioningAgentStage(JsonElement details)
    {
        if (XboxAccount.ReadString(details, "message") is not { Length: <= 1000 } message)
            return null;
        var match = Regex.Match(message,
            @"\b(?:WaitingForServerToRegister|ServerStartStreamingV2CommandSent|IceExchangeComplete|NoStartStreamingResponse)\b",
            RegexOptions.CultureInvariant);
        return match.Success ? match.Value : null;
    }

    public Task<JsonElement> ConfigurationAsync(CancellationToken cancellation) =>
        CallAsync(HttpMethod.Get, "/configuration", null, cancellation);

    public Task KeepaliveAsync(CancellationToken cancellation) =>
        CallAsync(HttpMethod.Post, "/keepalive", new { }, cancellation);

    public async Task CloseAsync()
    {
        if (path is not { } opened)
            return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    await DeleteAsync(opened, deadline.Token);
                    path = null;
                    lease?.Complete();
                    return;
                }
                catch (HttpRequestException error) when (attempt < 2 && (error.StatusCode is null ||
                    error.StatusCode == HttpStatusCode.TooManyRequests || (int)error.StatusCode >= 500))
                {
                    await Task.Delay(250 * (attempt + 1), deadline.Token);
                }
            }
        }
        finally
        {
            lease?.Dispose();
            lease = null;
        }
    }

    private Task DeleteAsync(string resource, CancellationToken cancellation) =>
        RequestAsync(HttpMethod.Delete, resource, null, cancellation);

    public async Task<string> SdpAsync(string offer, CancellationToken cancellation)
    {
        await CallAsync(HttpMethod.Post, "/sdp", new
        {
            messageType = "offer", sdp = offer, requestId = "1",
            configuration = new
            {
                chatConfiguration = new
                {
                    bytesPerSample = 2, expectedClipDurationMs = 20,
                    format = new { codec = "opus", container = "webm" },
                    numChannels = 1, sampleFrequencyHz = 24000
                },
                chat = Channel(1), control = Channel(3), input = Channel(8), message = Channel(1)
            }
        }, cancellation);
        return (await PollAsync("/sdp", cancellation)).GetProperty("sdp").GetString()!;
    }

    public async Task<IceCandidate[]> IceAsync(JsonElement candidates, CancellationToken cancellation)
    {
        await CallAsync(HttpMethod.Post, "/ice", new { messageType = "iceCandidate", candidate = candidates }, cancellation);
        var response = await PollAsync("/ice", cancellation);
        return response.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.Object).Select(value => new IceCandidate(
            XboxAccount.ReadString(value, "candidate") ?? "",
            value.TryGetProperty("sdpMid", out var mid) && mid.ValueKind != JsonValueKind.Null ? mid.ToString() : "0",
            ParseMediaIndex(value)))
            .Where(value => value.Index >= 0)
            .ToArray();
    }

    public static IEnumerable<(string, int)> Endpoints(JsonElement configuration)
    {
        if (!configuration.TryGetProperty("serverDetails", out var details) || details.ValueKind != JsonValueKind.Object)
            yield break;
        if (XboxAccount.ReadString(details, "ipV4Address") is { } ipv4 &&
            details.TryGetProperty("ipV4Port", out var ipv4Port) && int.TryParse(ipv4Port.ToString(), out int port4))
            yield return (ipv4, port4);
        if (XboxAccount.ReadString(details, "ipAddress") is { } ip)
        {
            if (details.TryGetProperty("port", out var advertised) && int.TryParse(advertised.ToString(), out int port))
                yield return (ip, port);
            yield return (ip, 9002);
        }
    }

    private async Task<JsonElement> PollAsync(string resource, CancellationToken cancellation)
    {
        for (int poll = 0; poll < 60; poll++)
        {
            var result = await CallAsync(HttpMethod.Get, resource, null, cancellation);
            if (XboxAccount.ReadString(result, "exchangeResponse") is { Length: > 0 } exchange)
                return JsonSerializer.Deserialize<JsonElement>(exchange);
            await Task.Delay(750, cancellation);
        }
        throw new TimeoutException("Xbox no completó la negociación WebRTC.");
    }

    private Task<JsonElement> CallAsync(HttpMethod method, string resource, object? body, CancellationToken cancellation) =>
        RequestAsync(method, (path ?? throw new InvalidOperationException()) + resource, body, cancellation);

    private async Task<JsonElement> RequestAsync(HttpMethod method, string resource, object? body,
        CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(method, new Uri(access.Origin, resource))
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Add("X-Gssv-Client", "XboxComBrowser");
        request.Headers.Add("X-MS-Device-Info", SessionProtocol.DeviceInfo);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(body));
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        using var response = await XboxAccount.Http.SendAsync(request, cancellation);
        if (method == HttpMethod.Delete && (response.IsSuccessStatusCode ||
            response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone))
            return default;
        string text = await response.Content.ReadAsStringAsync(cancellation);
        if (!response.IsSuccessStatusCode)
        {
            string step = method == HttpMethod.Delete ? "cierre" : resource[(resource.LastIndexOf('/') + 1)..];
            string? code = null;
            try
            {
                using var error = JsonDocument.Parse(text);
                var root = error.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("errorDetails", out var nested))
                    root = nested;
                code = DiagnosticCode(root, "code") ?? DiagnosticCode(root, "errorCode");
            }
            catch (JsonException) { }
            string suffix = code is null ? "" : $" ({code})";
            throw new SessionRequestException($"Xbox respondió HTTP {(int)response.StatusCode} en {step}{suffix}.",
                response.StatusCode);
        }
        return string.IsNullOrWhiteSpace(text) ? default : JsonSerializer.Deserialize<JsonElement>(text);
    }

    private static object Channel(int max) => new { minVersion = 1, maxVersion = max };
    private static string? DiagnosticCode(JsonElement details, string key)
    {
        if (details.ValueKind != JsonValueKind.Object || !details.TryGetProperty(key, out var value))
            return null;
        return SessionProtocol.Diagnostic(value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number when value.TryGetInt64(out _) => value.GetRawText(),
            _ => null
        });
    }

    private static int ParseMediaIndex(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("sdpMLineIndex", out var value) || value.ValueKind == JsonValueKind.Null)
            return 0;
        return int.TryParse(value.ToString(), out int index) ? index : -1;
    }
}
