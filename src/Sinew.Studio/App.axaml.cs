using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Sinew.Studio;

public sealed partial class App : Application
{
    /// <summary>The command line, set by Main before Avalonia starts.</summary>
    internal static StartOptions Options { get; set; } = new();

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        StudioThemes.Register(this);
        RequestedThemeVariant = StudioSettings.Variant(StudioSettings.Theme);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(Options);
            desktop.MainWindow = window;
            if (Options.SmokeTest)
            {
                window.Opened += async (_, _) =>
                {
                    int exitCode = await SmokeTest.RunAsync(window);
                    await window.CleanUpAsync();
                    Console.Out.Flush();
                    desktop.Shutdown(exitCode);
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
