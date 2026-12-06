using System.Windows;
using System.Windows.Input;

namespace XboxRemoteLAN;

public partial class MainWindow
{
    private bool fullscreen;
    private bool hudEnabled = true;
    private WindowState previousWindowState;
    private WindowStyle previousWindowStyle;
    private ResizeMode previousResizeMode;

    private void FullscreenClick(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 || (e.Key == Key.Escape && fullscreen))
        {
            e.Handled = true;
            ToggleFullscreen();
        }
        else if (e.Key == Key.F7)
        {
            e.Handled = true;
            ShowImageSettings();
        }
        else if (e.Key == Key.F8)
        {
            e.Handled = true;
            hudEnabled = !hudEnabled;
            UpdateVideoHud();
        }
        else if (e.Key == Key.F9 && playing)
        {
            e.Handled = true;
            _ = ToggleFrameGenerationAsync();
        }
        else if (e.Key == Key.F10 && playing)
        {
            e.Handled = true;
            _ = ToggleSuperResolutionAsync();
        }
    }

    private void ToggleFullscreen()
    {
        if (fullscreen)
        {
            fullscreen = false;
            WindowState = WindowState.Normal;
            WindowStyle = previousWindowStyle;
            ResizeMode = previousResizeMode;
            WindowState = previousWindowState;
            Controls.Visibility = Visibility.Visible;
            ExitFullscreen.Visibility = Visibility.Collapsed;
            Layout.Margin = new Thickness(16);
            return;
        }

        previousWindowState = WindowState;
        previousWindowStyle = WindowStyle;
        previousResizeMode = ResizeMode;
        fullscreen = true;
        WindowState = WindowState.Normal;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        Controls.Visibility = Visibility.Collapsed;
        ExitFullscreen.Visibility = Visibility.Visible;
        Layout.Margin = new Thickness(0);
    }

    private void UpdateVideoHud() =>
        VideoHud.Visibility = hudEnabled && session ? Visibility.Visible : Visibility.Collapsed;

    private void ShowFrameStats(double? input, double? output, double? ping) =>
        FrameStats.Text = $"Entrada {Fps(input)}  ·  Salida {Fps(output)}  ·  {PingLabel(ping)}";

    private static string Fps(double? rate) => rate is { } value ? $"{value:0.0} fps" : "— fps";
}
