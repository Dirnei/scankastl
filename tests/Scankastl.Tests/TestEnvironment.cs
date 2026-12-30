using System.Runtime.CompilerServices;

namespace Scankastl.Tests;

internal static class TestEnvironment
{
    // Test hosts would otherwise each watch the configuration files, which exhausts the inotify limit on Linux.
    [ModuleInitializer]
    internal static void Initialize() => Environment.SetEnvironmentVariable("DOTNET_HOSTBUILDER__RELOADCONFIGONCHANGE", "false");
}
