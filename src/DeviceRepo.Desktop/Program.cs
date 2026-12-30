using Avalonia;

namespace DeviceRepo.Desktop;

public static class Program
{
    /// <summary>Where the library is kept. OPENFIELDHUB_DATA or --data moves it, for example to a second library. DEVICEREPO_DATA is the name from before 3.0.</summary>
    public static string DataFolder { get; private set; } = Environment.GetEnvironmentVariable("OPENFIELDHUB_DATA") is { Length: > 0 } folder ? folder
        : Environment.GetEnvironmentVariable("DEVICEREPO_DATA") is { Length: > 0 } old ? old
        : NormalFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create));

    /// <summary>Up to 2.x the folder had another name. Where it exists, it holds the library and the sign-in, so it stays in use.</summary>
    internal static string NormalFolder(string parent) => Path.Combine(parent, Directory.Exists(Path.Combine(parent, "DeviceFileRepository")) ? "DeviceFileRepository" : "OpenFieldHub");

    [STAThread]
    public static int Main(string[] args)
    {
        if (Array.IndexOf(args, "--data") is >= 0 and var i && i + 1 < args.Length) DataFolder = Path.GetFullPath(args[i + 1]);
        try { return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        catch (Exception ex)
        {
            // A desktop app has no console, so leave a trace that can be sent along with a problem report.
            try { Directory.CreateDirectory(DataFolder); File.AppendAllText(Path.Combine(DataFolder, "error.log"), $"{DateTime.Now:O} {ex}\n\n"); } catch (IOException) { }
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
