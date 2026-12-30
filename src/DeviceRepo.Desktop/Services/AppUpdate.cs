using DeviceRepo.Core.Updates;

namespace DeviceRepo.Desktop.Services;

/// <summary>A newer app on the server. Without files the server has none to offer.</summary>
/// <param name="Problem">Why files that the server offers are not used.</param>
/// <param name="Required">The app cannot sync until it is updated.</param>
public sealed record AppUpdate(string Version, bool Required, List<ReleaseFile> Files, string? Problem = null)
{
    public static string OwnVersion { get; } = typeof(AppUpdate).Assembly.GetName().Version!.ToString(3);

    /// <summary>The files for the way in which this copy was installed.</summary>
    public static List<ReleaseFile> Matching(IEnumerable<ReleaseFile> files, string folder, bool windows, bool readers)
    {
        string[] kinds = windows ? [File.Exists(Path.Combine(folder, "Uninstall.exe")) ? ReleaseKinds.WindowsSetup : ReleaseKinds.WindowsPortable]
            : !folder.StartsWith("/opt/openfieldhub", StringComparison.Ordinal) ? [ReleaseKinds.LinuxTar] : readers ? [ReleaseKinds.LinuxDeb, ReleaseKinds.LinuxReaders] : [ReleaseKinds.LinuxDeb];
        return [.. files.Where(f => kinds.Contains(f.Kind))];
    }

    /// <summary>What the person does with the downloaded files.</summary>
    public static string NextStep(List<ReleaseFile> files) => files[0].Kind switch
    {
        ReleaseKinds.WindowsSetup => "Close this app and run the file to install it.",
        ReleaseKinds.WindowsPortable => "Close this app and unpack the file over the old folder.",
        ReleaseKinds.LinuxDeb => $"Close this app and install it in that folder with: sudo apt install {string.Join(' ', files.Select(f => "./" + f.Name))}",
        _ => "Close this app and unpack the file over the old folder.",
    };
}
