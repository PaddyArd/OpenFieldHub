using System.Runtime.CompilerServices;

namespace DeviceRepo.Tests;

internal static class Offline
{
    /// <summary>The servers in the tests must not ask the real GitHub. The tests of updates turn it on, with a made-up one.</summary>
    [ModuleInitializer]
    internal static void Set() => Environment.SetEnvironmentVariable("UPDATE_CHECK", "off");
}
