using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
namespace SoundConvertClient;

public partial class App:Application
{
    public static event Action<MainWindow>? WindowCreated;
    // Theme is local to the desktop. The separate audio engine owns settings.json.
    static string ThemeFile => Path.Combine(LocalStore.Root,"theme.txt");
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        try {
            if(File.Exists(ThemeFile))
                RequestedThemeVariant=File.ReadAllText(ThemeFile).Trim() switch {
                    "Dark"=>ThemeVariant.Dark, "Light"=>ThemeVariant.Light, _=>ThemeVariant.Default
                };
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
    }
    public void SelectTheme(ThemeVariant theme)
    {
        RequestedThemeVariant=theme;
        try {
            Directory.CreateDirectory(LocalStore.Root);
            File.WriteAllText(ThemeFile,theme==ThemeVariant.Light?"Light":theme==ThemeVariant.Dark?"Dark":"Default");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) {
            System.Diagnostics.Trace.WriteLine("主题仅在本次运行生效 "+e.Message);
        }
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window=new MainWindow();desktop.MainWindow=window;WindowCreated?.Invoke(window);
        }
        base.OnFrameworkInitializationCompleted();
    }
}

