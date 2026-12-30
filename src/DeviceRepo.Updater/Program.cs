using DeviceRepo.Updater;

// The update helper. It has control of Docker, so it has no network and listens to nothing but one file.
static string Folder(string name, string normal) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } f ? f : normal;
static void Log(string text) => Console.WriteLine($"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} {text}");

var options = new UpdaterOptions
{
    Data = Folder("DATA_DIR", "/data"), Downloads = Folder("DOWNLOADS_DIR", "/downloads"), Backups = Folder("BACKUPS_DIR", "/backups"),
    Keep = int.TryParse(Environment.GetEnvironmentVariable("BACKUPS_KEEP"), out var keep) ? keep : 3,
};
using var docker = new Docker(Folder("DOCKER_SOCKET", "/var/run/docker.sock"));
var updater = new Updater(docker, options, Environment.MachineName, Log);
using var closing = new CancellationTokenSource();
AppDomain.CurrentDomain.ProcessExit += (_, _) => closing.Cancel();

await updater.StartAsync();
Log("Waiting for updates.");
// Apart from the work, so that the server also sees the helper during a long backup.
var seen = Task.Run(async () => { while (true) { await Task.Delay(TimeSpan.FromSeconds(15)); try { updater.Seen(); } catch (IOException ex) { Log(ex.Message); } } });
while (!closing.IsCancellationRequested)
{
    await updater.CheckAsync();
    await Task.Delay(options.Poll);
}
