using Avalonia;

namespace Sinew.Studio;

internal static class Program
{
    // Avalonia needs Main to run on an STA thread on Windows. Nothing may touch Avalonia types
    // before AppBuilder is configured.
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is [Agents.FakeAgent.Option])
        {
            return Agents.FakeAgent.Run();
        }

        if (args is [Agents.StudioMcpServer.BridgeOption, var port, var token])
        {
            return Agents.StudioMcpServer.RunBridge(port, token);
        }

        StartOptions options;
        try
        {
            options = StartOptions.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"sinew-studio: {ex.Message}");
            Console.Error.WriteLine(StartOptions.Usage);
            return 2;
        }

        if (options.ShowHelp)
        {
            Console.WriteLine(StartOptions.Usage);
            return 0;
        }

        if (options.ShowVersion)
        {
            Console.WriteLine($"Sinew Studio {StudioInfo.Version} (Sinew engine {StudioInfo.EngineVersion})");
            return 0;
        }

        StartupEnvironment.Prepare();

        App.Options = options;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Also used by the Avalonia previewer, which calls it without arguments.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
