using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Styling;

namespace SoundConvertClient.Controls;

public partial class WindowTitleBar : UserControl
{
    public static readonly StyledProperty<bool> ShowConnectionProperty =
        AvaloniaProperty.Register<WindowTitleBar,bool>(nameof(ShowConnection));
    public static readonly StyledProperty<bool> IsOnlineProperty =
        AvaloniaProperty.Register<WindowTitleBar,bool>(nameof(IsOnline));
    public bool ShowConnection { get=>GetValue(ShowConnectionProperty); set=>SetValue(ShowConnectionProperty,value); }
    public bool IsOnline { get=>GetValue(IsOnlineProperty); set=>SetValue(IsOnlineProperty,value); }

    public WindowTitleBar()
    {
        InitializeComponent();
        AttachedToVisualTree+=(_,_)=>{
            if(Application.Current is App app){
                app.PropertyChanged+=OnAppChanged;
                UpdateTheme(app.RequestedThemeVariant);
            }
        };
        DetachedFromVisualTree+=(_,_)=>{
            if(Application.Current is App app)app.PropertyChanged-=OnAppChanged;
        };
    }

    void OnAppChanged(object? sender,AvaloniaPropertyChangedEventArgs e)
    {
        if(sender is App app && e.Property.Name==nameof(App.RequestedThemeVariant))
            UpdateTheme(app.RequestedThemeVariant);
    }
    void UpdateTheme(ThemeVariant? theme)
    {
        bool light=theme==ThemeVariant.Light, dark=theme==ThemeVariant.Dark;
        SystemTheme.IsChecked=!light&&!dark;
        LightTheme.IsChecked=light;
        DarkTheme.IsChecked=dark;
        ThemeButton.Content=light?"\uE706":dark?"\uE708":"\uE7F4";
        ToolTip.SetTip(ThemeButton,"切换主题 · "+(light?"浅色":dark?"深色":"跟随系统"));
    }
    void ThemeClicked(object? sender,RoutedEventArgs e)
    {
        if(sender is MenuItem item && Application.Current is App app)
            app.SelectTheme(item.Tag switch { "Light"=>ThemeVariant.Light, "Dark"=>ThemeVariant.Dark, _=>ThemeVariant.Default });
    }
    // The TitleBar element role delegates drag and double-click to the
    // platform. Buttons use distinct roles so a second click isn't a drag.
    Window? OwnerWindow=>TopLevel.GetTopLevel(this) as Window;
    void MinimizeClicked(object? sender,RoutedEventArgs e)
    {
        if(OwnerWindow is {} window)window.WindowState=WindowState.Minimized;
    }
    void MaximizeClicked(object? sender,RoutedEventArgs e)
    {
        if(OwnerWindow is {CanResize:true} window)
            window.WindowState=window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
    }
    void CloseClicked(object? sender,RoutedEventArgs e)=>OwnerWindow?.Close();
}
