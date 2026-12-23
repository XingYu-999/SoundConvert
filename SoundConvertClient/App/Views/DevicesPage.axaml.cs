using Avalonia.Controls;
namespace SoundConvertClient.Views;
public partial class DevicesPage : UserControl
{
    public DevicesPage() { InitializeComponent(); }
    void OpenConnectedFirmware(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window) window.ShowFirmwareFlasher(fromDeviceCard: true);
    }
}
