namespace UEManager.Core.Tests;

/// <summary>
/// Holds a file the way a running game or a virus scanner does, so that the manager cannot replace, move or delete it.
/// On Windows an open handle is enough. On Linux an open file can still be renamed or deleted, so the hold also takes
/// the write right off the file's folder until it is let go: the same refusal (access denied) a protected file gives.
/// </summary>
internal static class FileHold
{
    /// <param name="folders">How many folders up are held too: on Windows a file in use also stops its folders from being
    /// moved, so a test that moves the folder holding the file needs 2.</param>
    public static IDisposable Open(string path, FileShare share = FileShare.Read, int folders = 1)
    {
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, share);
        if (OperatingSystem.IsWindows())
            return stream;
        var held = new List<(string Folder, UnixFileMode Mode)>();
        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        for (var i = 0; i < folders && folder is not null; i++, folder = Path.GetDirectoryName(folder))
        {
            var mode = File.GetUnixFileMode(folder);
            File.SetUnixFileMode(folder, mode & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
            held.Add((folder, mode));
        }
        return new Release(stream, held);
    }

    private sealed class Release(FileStream stream, List<(string Folder, UnixFileMode Mode)> held) : IDisposable
    {
        public void Dispose()
        {
            foreach (var (folder, mode) in Enumerable.Reverse(held))
                File.SetUnixFileMode(folder, mode);
            stream.Dispose();
        }
    }
}
