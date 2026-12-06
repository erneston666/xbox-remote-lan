using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace XboxRemoteLAN;

public sealed record ImageSettings(
    int Brightness = 100, int Contrast = 100, int Saturation = 100, int Hue = 0,
    int Red = 100, int Green = 100, int Blue = 100);

public partial class MainWindow
{
    private void ImageSettingsClick(object sender, RoutedEventArgs e) => ShowImageSettings();

    private void ApplyImageSettings() => media.Send("imageSettings", prefs.Image ?? new ImageSettings());

    private void ShowImageSettings()
    {
        var stored = prefs.Image;
        var initial = stored ?? new ImageSettings();
        var panel = new StackPanel { Margin = new Thickness(18) };
        var window = new Window
        {
            Owner = this, Title = "Ajustes de imagen", Content = panel, Width = 440,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Slider brightness = Add("Brillo", 50, 150, initial.Brightness);
        Slider contrast = Add("Contraste", 50, 150, initial.Contrast);
        Slider saturation = Add("Saturación", 0, 200, initial.Saturation);
        Slider hue = Add("Tono", -180, 180, initial.Hue, "°");
        Slider red = Add("Rojo", 50, 150, initial.Red);
        Slider green = Add("Verde", 50, 150, initial.Green);
        Slider blue = Add("Azul", 50, 150, initial.Blue);
        Slider[] levels = [brightness, contrast, saturation, hue, red, green, blue];
        bool restoring = false;
        foreach (var level in levels)
            level.ValueChanged += (_, _) => { if (!restoring) Preview(); };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0)
        };
        var reset = new Button { Content = "Restablecer", Padding = new Thickness(10, 5, 10, 5) };
        reset.Click += (_, _) =>
        {
            restoring = true;
            foreach (var level in levels)
                level.Value = level == hue ? 0 : 100;
            restoring = false;
            Preview();
        };
        var done = new Button
        {
            Content = "Cerrar", IsCancel = true, Padding = new Thickness(10, 5, 10, 5),
            Margin = new Thickness(8, 0, 0, 0)
        };
        done.Click += (_, _) => window.Close();
        actions.Children.Add(reset);
        actions.Children.Add(done);
        panel.Children.Add(actions);
        window.ShowDialog();
        if (stored != prefs.Image)
            SavePreferences();

        void Preview()
        {
            prefs.Image = new((int)brightness.Value, (int)contrast.Value, (int)saturation.Value, (int)hue.Value,
                (int)red.Value, (int)green.Value, (int)blue.Value);
            ApplyImageSettings();
        }

        Slider Add(string label, int min, int max, int value, string unit = " %")
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 7) };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(105) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(56) });
            var name = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var current = new TextBlock { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var level = new Slider
            {
                Minimum = min, Maximum = max, Value = value, TickFrequency = 1,
                IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 10
            };
            AutomationProperties.SetName(level, label);
            current.Text = $"{level.Value:0}{unit}";
            level.ValueChanged += (_, _) => current.Text = $"{level.Value:0}{unit}";
            Grid.SetColumn(level, 1);
            Grid.SetColumn(current, 2);
            row.Children.Add(name);
            row.Children.Add(level);
            row.Children.Add(current);
            panel.Children.Add(row);
            return level;
        }
    }
}
