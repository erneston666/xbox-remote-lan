using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace XboxRemoteLAN;

internal sealed class MediaBridge(WebView2CompositionControl view)
{
    private const string MediaHost = "xbox-remote-lan.example";
    private const string MediaUrl = "https://" + MediaHost + "/Media.html";
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> pending = [];
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int nextId;
    private InvalidOperationException? failure;
    public bool Failed => failure is not null;
    public event Action<string, JsonElement>? Event;
    public event Action? ProcessFailed;

    public async Task InitializeAsync()
    {
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder:
            Path.Combine(XboxAccount.DataDirectory, "Media"), options: new CoreWebView2EnvironmentOptions(
                "--autoplay-policy=no-user-gesture-required --disable-features=WebRtcHideLocalIpsWithMdns"));
        await view.EnsureCoreWebView2Async(environment);
        var web = view.CoreWebView2;
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreDefaultContextMenusEnabled = false;
        web.Settings.AreBrowserAcceleratorKeysEnabled = false;
        web.NavigationStarting += (_, e) => e.Cancel = e.Uri != MediaUrl;
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        web.WebMessageReceived += Receive;
        web.ProcessFailed += (_, args) =>
        {
            if (args.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited)
                MarkFailed();
        };
        web.SetVirtualHostNameToFolderMapping(MediaHost, Path.Combine(AppContext.BaseDirectory, "Media"),
            CoreWebView2HostResourceAccessKind.Deny);
        web.Navigate(MediaUrl);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    public async Task<JsonElement> CallAsync(string command, object? value, CancellationToken cancellation)
    {
        int id = ++nextId;
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending.Add(id, completion);
        try
        {
            Post(new { command, value, id });
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(8), cancellation);
        }
        finally { pending.Remove(id); }
    }

    public void Send(string command, object? value = null)
    {
        if (!Failed && ready.Task.IsCompletedSuccessfully)
        {
            try { Post(new { command, value }); }
            catch (InvalidOperationException) when (Failed) { }
        }
    }

    public CoreWebView2SharedBuffer ShareFrameBuffer(int id, int width, int height,
        int outputWidth, int outputHeight, int multiplier, bool upscale)
    {
        var web = view.CoreWebView2;
        ulong bytes = checked(8 * ((ulong)width * (ulong)height +
            (ulong)outputWidth * (ulong)outputHeight * (ulong)(upscale ? multiplier : multiplier - 1)));
        var buffer = web.Environment.CreateSharedBuffer(bytes);
        try
        {
            web.PostSharedBufferToScript(buffer, CoreWebView2SharedBufferAccess.ReadWrite,
                JsonSerializer.Serialize(new { id, width, height, outputWidth, outputHeight, multiplier, upscale }));
            return buffer;
        }
        catch
        {
            buffer.Dispose();
            throw;
        }
    }

    private void Post(object message)
    {
        if (failure is not null)
            throw failure;
        try { view.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message)); }
        catch (InvalidOperationException error) when (error.Message.Contains("browser process crashed", StringComparison.OrdinalIgnoreCase))
        {
            MarkFailed();
            throw failure!;
        }
    }

    private void MarkFailed()
    {
        if (Failed)
            return;
        failure = new InvalidOperationException("WebView2 se cerró inesperadamente. Pulsa Conectar para recuperarlo.");
        ready.TrySetException(failure);
        foreach (var request in pending.Values)
            request.TrySetException(failure);
        ProcessFailed?.Invoke();
    }

    private void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (Failed || args.Source != MediaUrl)
            return;
        using var document = JsonDocument.Parse(args.WebMessageAsJson);
        var root = document.RootElement;
        if (root.TryGetProperty("id", out var id) && id.TryGetInt32(out int number) &&
            pending.TryGetValue(number, out var completion))
        {
            if (root.TryGetProperty("result", out var result))
                completion.TrySetResult(result.Clone());
            else
                completion.TrySetException(new InvalidOperationException("El motor WebRTC rechazó la operación."));
        }
        if (XboxAccount.ReadString(root, "event") is { } name)
        {
            if (name == "ready")
                ready.TrySetResult();
            else
                Event?.Invoke(name, root.TryGetProperty("data", out var data) ? data.Clone() : default);
        }
    }
}
