using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Web.WebView2.Wpf;
using XboxRemoteLAN.Core;

namespace XboxRemoteLAN;

public partial class MainWindow
{
    private readonly XboxAccount account = new();
    private MediaBridge media;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private CancellationTokenSource? operation;
    private Task current = Task.CompletedTask;
    private readonly string prefsPath = Path.Combine(XboxAccount.DataDirectory, "preferences.json");
    private readonly string consoleCachePath = Path.Combine(XboxAccount.DataDirectory, "consoles.json");
    private Preferences prefs = new();
    private Uri? verifyUri;
    private string? userCode;
    private bool loadingConsoles, mediaReady, closing, exitReady;

    private MediaBridge CreateMediaBridge()
    {
        var bridge = new MediaBridge(Video);
        bridge.Event += OnMediaEvent;
        bridge.ProcessFailed += () =>
        {
            if (media != bridge || closing)
                return;
            const string notice = "WebView2 se cerró inesperadamente. Pulsa Conectar para recuperarlo.";
            Status.Text = notice;
            if (session)
            {
                consoleNotice = notice;
                operation?.Cancel();
            }
            UpdateButtons();
        };
        return bridge;
    }

    private async Task RecoverMediaAsync()
    {
        Status.Text = "Reiniciando el motor de vídeo WebView2…";
        var old = Video;
        var host = (Panel)old.Parent;
        int position = host.Children.IndexOf(old);
        host.Children.RemoveAt(position);
        try { old.Dispose(); }
        catch (Exception error) { Trace.TraceWarning($"WebView2 disposal failed ({error.GetType().Name})."); }
        Video = new WebView2CompositionControl { Focusable = false, IsHitTestVisible = false };
        host.Children.Insert(position, Video);
        media = CreateMediaBridge();
        mediaReady = false;
        await media.InitializeAsync();
        mediaReady = true;
        ApplyImageSettings();
    }

    private sealed class Preferences
    {
        public string? ConsoleId { get; set; }
        public Dictionary<string, string> Addresses { get; set; } = [];
        public ImageSettings? Image { get; set; }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e) => await RunAsync("Inicio", async token =>
    {
        Status.Text = "Cargando cuenta y motor multimedia…";
        prefs = await Task.Run(() => File.Exists(prefsPath)
            ? JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(prefsPath)) ?? new() : new(), token);
        await Task.Run(account.RestoreAsync, token);
        if (account.IsLinked && File.Exists(consoleCachePath))
        {
            try
            {
                byte[] cached = await File.ReadAllBytesAsync(consoleCachePath, token);
                ShowConsoles(JsonSerializer.Deserialize<XboxConsole[]>(cached) ?? []);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Xbox console cache could not be read.");
            }
        }
        await media.InitializeAsync();
        mediaReady = true;
        ApplyImageSettings();
        if (account.IsLinked)
        {
            if (SessionLease.HasPending)
            {
                Status.Text = "Recuperando el cierre de una sesión anterior…";
                try
                {
                    var api = new SessionApi(await account.HomeAsync(token));
                    await api.RecoverAsync(token);
                }
                catch (Exception error) when (!token.IsCancellationRequested &&
                    error is System.Net.Http.HttpRequestException or TaskCanceledException)
                {
                    Metrics.Text = "Xbox sigue pendiente de confirmar el cierre anterior.";
                }
            }
            await LoadConsolesAsync(token);
        }
        else
            Status.Text = "Vincula tu cuenta Microsoft para listar tus consolas.";
    });

    private async void LinkClick(object sender, RoutedEventArgs e) => await RunAsync("Cuenta Microsoft", async token =>
    {
        Status.Text = "Solicitando código de vinculación…";
        var code = await account.BeginAsync(token);
        verifyUri = code.VerificationUri;
        userCode = code.UserCode;
        CopyCode.Content = $"Copiar código {userCode}";
        CopyCode.Visibility = Visibility.Visible;
        Verify.Visibility = Visibility.Visible;
        Status.Text = "Introduce el código mostrado en el sitio de Microsoft.";
        try { await account.LinkAsync(code, token); }
        finally
        {
            Verify.Visibility = Visibility.Collapsed;
            CopyCode.Visibility = Visibility.Collapsed;
            CopyCode.Content = null;
            userCode = null;
            verifyUri = null;
        }
        await LoadConsolesAsync(token);
    });

    private void VerifyClick(object sender, RoutedEventArgs e)
    {
        if (verifyUri is not { } uri)
            return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { Status.Text = $"Abre {uri} en tu navegador e introduce el código."; }
    }

    private void CopyCodeClick(object sender, RoutedEventArgs e)
    {
        if (userCode is null)
            return;
        try { Clipboard.SetText(userCode); }
        catch (System.Runtime.InteropServices.COMException) { Status.Text = "No se pudo copiar el código."; }
    }

    private async void RefreshClick(object sender, RoutedEventArgs e) =>
        await RunAsync("Lista de consolas", LoadConsolesAsync);

    private async void UnlinkClick(object sender, RoutedEventArgs e) => await RunAsync("Cuenta Microsoft", async _ =>
    {
        await Task.Run(account.Unlink);
        try { File.Delete(consoleCachePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Xbox console cache could not be removed.");
        }
        Consoles.ItemsSource = null;
        Address.Clear();
        Metrics.Text = TestStatus.Text = "";
        Status.Text = "Sesión de Microsoft cerrada.";
    });

    private async Task LoadConsolesAsync(CancellationToken token)
    {
        Status.Text = "Buscando tus consolas…";
        var consoles = await account.ConsolesAsync(token);
        ShowConsoles(consoles);
        try
        {
            string staging = consoleCachePath + ".tmp";
            await File.WriteAllBytesAsync(staging, JsonSerializer.SerializeToUtf8Bytes(consoles), token);
            token.ThrowIfCancellationRequested();
            File.Move(staging, consoleCachePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("Xbox console cache could not be written.");
        }
        Status.Text = consoles.Length == 0 ? "Tu cuenta no tiene consolas disponibles." : "Selecciona la Xbox y conecta.";
    }

    private void ShowConsoles(XboxConsole[] consoles)
    {
        loadingConsoles = true;
        try
        {
            Consoles.ItemsSource = consoles;
            Consoles.SelectedItem = consoles.FirstOrDefault(value => value.Id == prefs.ConsoleId) ?? consoles.FirstOrDefault();
        }
        finally { loadingConsoles = false; }
        ApplyConsole();
    }

    private void ConsoleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && !loadingConsoles)
            ApplyConsole();
    }

    private void ApplyConsole()
    {
        if (Consoles.SelectedItem is XboxConsole console)
        {
            prefs.ConsoleId = console.Id;
            Address.Text = prefs.Addresses.GetValueOrDefault(console.Id, "");
            SavePreferences();
        }
        UpdateButtons();
    }

    private void SaveAddress(object sender, KeyboardFocusChangedEventArgs e) => RememberAddress();

    private void RememberAddress()
    {
        if (Consoles.SelectedItem is not XboxConsole console)
            return;
        string address = Address.Text.Trim();
        if (address.Length == 0)
            prefs.Addresses.Remove(console.Id);
        else if (LanRoute.IsPrivateAddress(address))
            prefs.Addresses[console.Id] = address;
        else
            return;
        SavePreferences();
    }

    private void SavePreferences()
    {
        try
        {
            Directory.CreateDirectory(XboxAccount.DataDirectory);
            string temporary = prefsPath + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(prefs));
            File.Move(temporary, prefsPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Metrics.Text = "No se pudieron guardar las preferencias.";
        }
    }

    private async Task RunAsync(string stage, Func<CancellationToken, Task> action)
    {
        if (operation is not null || closing)
            return;
        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        UpdateButtons();
        try
        {
            current = action(cancellation.Token);
            await current;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Status.Text = "Operación cancelada."; }
        catch (Exception ex) { Status.Text = $"{stage} · {Describe(ex)}"; }
        finally
        {
            current = Task.CompletedTask;
            operation = null;
            UpdateButtons();
        }
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (exitReady)
            return;
        e.Cancel = true;
        if (closing)
            return;
        closing = true;
        if (session)
            Status.Text = "Cerrando la sesión en Xbox…";
        operation?.Cancel();
        try { await current; }
        catch (Exception) { }
        await System.Windows.Threading.Dispatcher.Yield();
        try { Video.Dispose(); }
        catch (Exception error) { Trace.TraceWarning($"WebView2 disposal failed ({error.GetType().Name})."); }
        exitReady = true;
        Close();
    }

    private void UpdateButtons()
    {
        bool idle = operation is null;
        Link.IsEnabled = idle && !account.IsLinked;
        Refresh.IsEnabled = Unlink.IsEnabled = idle && account.IsLinked;
        Consoles.IsEnabled = Address.IsEnabled = idle && account.IsLinked;
        Connect.IsEnabled = idle && Consoles.SelectedItem is XboxConsole;
        Test.IsEnabled = Connect.IsEnabled || playing;
        Test.Content = testRequested ? "Cancelar prueba" : "Test de velocidad";
        Stop.IsEnabled = !idle;
        Stop.Content = playing ? "Salir de la sesión" : "Cancelar";
        FrameGenerationButton.IsEnabled = playing && !changingVideoEffects && !stoppingFrameGeneration;
        SuperResolutionButton.IsEnabled = FrameGenerationButton.IsEnabled && IsDlssInput;
    }

    private static string Describe(Exception error) => error switch
    {
        SessionRequestException sessionError => sessionError.Message,
        System.Net.Http.HttpRequestException { StatusCode: { } status } => $"El servicio respondió con HTTP {(int)status}.",
        System.Net.Http.HttpRequestException or TaskCanceledException => "No se pudo completar la solicitud de red.",
        InvalidOperationException or TimeoutException or InvalidDataException => error.Message,
        _ => $"Error de Windows ({error.GetType().Name})."
    };
}
