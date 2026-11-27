using System.Text.RegularExpressions;

namespace UEManager.Core.Tests;

/// <summary>The tests were written with Windows paths. On Linux, C:\Downloads\x.zip becomes /Downloads/x.zip.</summary>
internal static partial class TestPaths
{
    public static string Native(string path) =>
        OperatingSystem.IsWindows() ? path : Drive().Replace(path, "/").Replace('\\', '/');

    [GeneratedRegex(@"^[A-Za-z]:\\")]
    private static partial Regex Drive();
}
