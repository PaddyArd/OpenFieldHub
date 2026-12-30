using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using DeviceRepo.Desktop.Services;
using DeviceRepo.Desktop.Views;

namespace DeviceRepo.Desktop;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var state = AppState.Open(Program.DataFolder);
            ApplyTheme(state.Settings.Theme);
            desktop.MainWindow = new MainWindow(state);
            desktop.Exit += (_, _) => state.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static void ApplyTheme(string theme) =>
        Current!.RequestedThemeVariant = theme switch { "light" => ThemeVariant.Light, "system" => ThemeVariant.Default, _ => ThemeVariant.Dark };
}
