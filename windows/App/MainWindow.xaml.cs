using System.Windows;
using XboxRemoteLAN.Core;

namespace XboxRemoteLAN;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        media = CreateMediaBridge();
        controllerTimer.Tick += (_, _) => ControllerTick();
        Resolution.ItemsSource = StreamResolution.Options;
        Resolution.SelectedItem = StreamResolution.Maximum;
        UpdateButtons();
    }
}
