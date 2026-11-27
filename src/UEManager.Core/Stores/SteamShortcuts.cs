using System.Text;

namespace UEManager.Core.Stores;

/// <summary>
/// A game added to Steam with "Add a Non-Steam Game". Steam runs it with Proton in its own prefix,
/// steamapps/compatdata/&lt;app id&gt;, made at its first start.
/// </summary>
/// <param name="AppId">The shortcut's id, which also names its compatdata folder.</param>
/// <param name="Exe">The exe, without the quotes Steam keeps around it.</param>
/// <param name="PrefixFolder">Its compatdata folder (holding pfx), or null before the first start with Proton.</param>
/// <param name="ProtonVersion">The Proton that made or last updated the prefix, from its version file.</param>
/// <param name="ConfigFile">The shortcuts.vdf the shortcut is in.</param>
public sealed record SteamShortcut(uint AppId, string Name, string Exe, string StartDir, string LaunchOptions, string AccountId,
    string? PrefixFolder, string? ProtonVersion, string ConfigFile = "")
{
    /// <summary>Starts the shortcut through Steam, as its library entry does.</summary>
    public string LaunchUri => $"steam://rungameid/{((ulong)AppId << 32) | 0x02000000}";
}

/// <summary>
/// Reads Steam's non-Steam game shortcuts (userdata/&lt;account&gt;/config/shortcuts.vdf, binary KeyValues), and changes one
/// shortcut's launch options (<see cref="SetLaunchOptions"/>): only while Steam is closed, and only in a file this code
/// writes back byte for byte.
/// </summary>
public static class SteamShortcuts
{
    /// <summary>Every shortcut of every account on this machine.</summary>
    public static IReadOnlyList<SteamShortcut> Read(IEnumerable<string>? steamRoots = null)
    {
        var shortcuts = new List<SteamShortcut>();
        foreach (var root in steamRoots ?? SteamLibrary.SteamRoots())
        {
            var userdata = Path.Combine(root, "userdata");
            if (!Directory.Exists(userdata))
                continue;
            foreach (var account in Directory.GetDirectories(userdata))
            {
                var file = Path.Combine(account, "config", "shortcuts.vdf");
                if (!File.Exists(file))
                    continue;
                try
                {
                    foreach (var entry in Parse(File.ReadAllBytes(file)))
                    {
                        var appId = unchecked((uint)entry.Int("appid"));
                        var prefix = Path.Combine(root, "steamapps", "compatdata", appId.ToString());
                        var hasPrefix = Directory.Exists(Path.Combine(prefix, "pfx"));
                        shortcuts.Add(new SteamShortcut(appId, entry.Text("AppName") ?? entry.Text("appname") ?? "",
                            (entry.Text("Exe") ?? "").Trim().Trim('"'), (entry.Text("StartDir") ?? "").Trim().Trim('"'),
                            entry.Text("LaunchOptions") ?? "", Path.GetFileName(account),
                            hasPrefix ? prefix : null, hasPrefix ? ReadVersion(prefix) : null, file));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
                {
                    Log.Warn($"Steam's shortcuts '{file}' could not be read: {ex.Message}");
                }
            }
        }
        return shortcuts;
    }

    /// <summary>The shortcuts that start an exe in this game folder.</summary>
    public static IReadOnlyList<SteamShortcut> For(string gameRoot, IEnumerable<string>? steamRoots = null)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot)) + Path.DirectorySeparatorChar;
        return Read(steamRoots)
            .Where(s => s.Exe.Length > 0 && Path.GetFullPath(s.Exe).StartsWith(root, StringComparison.Ordinal))
            .ToList();
    }

    /// <summary>
    /// Sets a shortcut's launch options in its shortcuts.vdf. Steam rewrites that file when it exits, so it must be closed.
    /// The file is only changed when it reads and writes back to the very same bytes (so nothing in it is lost); the old
    /// file is kept as shortcuts.vdf.uemm-backup, and the new one is read back before it replaces the old one.
    /// </summary>
    /// <exception cref="InvalidOperationException">Steam is running, or the shortcut is no longer in the file.</exception>
    /// <exception cref="FormatException">The file is not one this code can rewrite safely.</exception>
    public static void SetLaunchOptions(SteamShortcut shortcut, string options, bool checkSteam = true)
    {
        if (checkSteam && SteamLaunchOptions.IsSteamRunning())
            throw new InvalidOperationException("Close Steam first: it rewrites its shortcuts when it exits, so the change would be lost.");
        var data = File.ReadAllBytes(shortcut.ConfigFile);
        var root = KvNode.Parse(data);
        if (!root.Write().AsSpan().SequenceEqual(data))
            throw new FormatException($"'{shortcut.ConfigFile}' has a form this app cannot rewrite safely. Set the launch options in Steam.");
        var entry = root.Child("shortcuts")?.Children().FirstOrDefault(m => unchecked((uint)m.Int("appid")) == shortcut.AppId)
            ?? throw new InvalidOperationException($"The shortcut \"{shortcut.Name}\" is no longer in Steam's shortcuts.");
        entry.SetString("LaunchOptions", options);
        var written = entry.Root.Write();
        var check = Parse(written).FirstOrDefault(e => unchecked((uint)e.Int("appid")) == shortcut.AppId);
        if (check?.Text("LaunchOptions") != options)
            throw new FormatException("The new launch options did not read back as written; nothing was changed.");
        File.Copy(shortcut.ConfigFile, shortcut.ConfigFile + ".uemm-backup", overwrite: true);
        var temporary = shortcut.ConfigFile + ".uemm-new";
        File.WriteAllBytes(temporary, written);
        File.Move(temporary, shortcut.ConfigFile, overwrite: true);
        Log.Info($"Launch options of the Steam shortcut \"{shortcut.Name}\" set to: {options} (old file kept as {shortcut.ConfigFile}.uemm-backup).");
    }

    /// <summary>
    /// Binary KeyValues kept exactly as read: every item with its type, key and raw value, in order, so writing it back
    /// gives the same bytes. Only maps, strings and 32-bit numbers are looked into.
    /// </summary>
    internal sealed class KvNode
    {
        private readonly List<(byte Type, string Key, object Value)> items = [];

        private KvNode(KvNode? parent) => Parent = parent;

        public KvNode? Parent { get; }

        public KvNode Root => Parent?.Root ?? this;

        public static KvNode Parse(byte[] data)
        {
            var position = 0;
            var root = new KvNode(null);
            Read(data, ref position, root);
            if (position != data.Length)
                throw new FormatException("There is more after the end of the data.");
            return root;
        }

        private static void Read(byte[] data, ref int position, KvNode node)
        {
            while (true)
            {
                var type = ReadByte(data, ref position);
                if (type == End)
                    return;
                var key = ReadKey(data, ref position);
                object value = type switch
                {
                    Map => ReadChild(data, ref position, node),
                    String => ReadKey(data, ref position),
                    Int32 or Float or Pointer or Color => Take(data, ref position, 4).ToArray(),
                    UInt64 or Int64 => Take(data, ref position, 8).ToArray(),
                    _ => throw new FormatException($"Value type {type} is not one this code rewrites."),
                };
                node.items.Add((type, key, value));
            }
        }

        private static KvNode ReadChild(byte[] data, ref int position, KvNode parent)
        {
            var child = new KvNode(parent);
            Read(data, ref position, child);
            return child;
        }

        public KvNode? Child(string key) =>
            items.FirstOrDefault(i => i.Type == Map && i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value as KvNode;

        public IEnumerable<KvNode> Children() => items.Where(i => i.Type == Map).Select(i => (KvNode)i.Value);

        public int Int(string key) =>
            items.FirstOrDefault(i => i.Type == Int32 && i.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value is byte[] bytes
                ? BitConverter.ToInt32(bytes) : 0;

        /// <summary>Replaces the string of this key, keeping its place; adds it at the end when there is none.</summary>
        public void SetString(string key, string value)
        {
            var index = items.FindIndex(i => i.Type == String && i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                items[index] = (String, items[index].Key, value);
            else
                items.Add((String, key, value));
        }

        public byte[] Write()
        {
            using var stream = new MemoryStream();
            Write(stream);
            return stream.ToArray();
        }

        private void Write(Stream stream)
        {
            foreach (var (type, key, value) in items)
            {
                stream.WriteByte(type);
                WriteText(stream, key);
                switch (value)
                {
                    case KvNode child:
                        child.Write(stream);
                        break;
                    case string text:
                        WriteText(stream, text);
                        break;
                    case byte[] bytes:
                        stream.Write(bytes);
                        break;
                }
            }
            stream.WriteByte(End);
        }

        private static void WriteText(Stream stream, string text)
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.WriteByte(0);
        }
    }

    private static string? ReadVersion(string prefix)
    {
        try
        {
            var file = Path.Combine(prefix, "version");
            return File.Exists(file) ? File.ReadAllText(file).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>One shortcut's values: strings and 32-bit numbers by key.</summary>
    internal sealed class Entry
    {
        public Dictionary<string, string> Texts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> Ints { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? Text(string key) => Texts.GetValueOrDefault(key);
        public int Int(string key) => Ints.GetValueOrDefault(key);
    }

    private const byte Map = 0x00, String = 0x01, Int32 = 0x02, Float = 0x03, Pointer = 0x04, WideString = 0x05,
        Color = 0x06, UInt64 = 0x07, End = 0x08, Int64 = 0x0A;

    /// <summary>
    /// Binary KeyValues: each item is a type byte, a key ending in 0, and a value; a map ends with 0x08. The file is
    /// "shortcuts" { "0" { appid, AppName, Exe, … }, "1" { … } }.
    /// </summary>
    internal static IReadOnlyList<Entry> Parse(byte[] data)
    {
        var position = 0;
        if (ReadByte(data, ref position) != Map || !ReadKey(data, ref position).Equals("shortcuts", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("Not a shortcuts.vdf file.");
        var entries = new List<Entry>();
        while (true)
        {
            var type = ReadByte(data, ref position);
            if (type == End)
                return entries;
            ReadKey(data, ref position);
            if (type != Map)
                throw new FormatException("A shortcut is not a map.");
            var entry = new Entry();
            ReadMap(data, ref position, entry, depth: 0);
            entries.Add(entry);
        }
    }

    private static void ReadMap(byte[] data, ref int position, Entry entry, int depth)
    {
        while (true)
        {
            var type = ReadByte(data, ref position);
            if (type == End)
                return;
            var key = ReadKey(data, ref position);
            switch (type)
            {
                case Map:
                    // Nested maps such as tags: read past them; only the shortcut's own values count.
                    ReadMap(data, ref position, depth == 0 ? new Entry() : entry, depth + 1);
                    break;
                case String:
                    var text = ReadKey(data, ref position);
                    if (depth == 0)
                        entry.Texts[key] = text;
                    break;
                case Int32:
                    var value = BitConverter.ToInt32(Take(data, ref position, 4));
                    if (depth == 0)
                        entry.Ints[key] = value;
                    break;
                case Float or Pointer or Color:
                    Take(data, ref position, 4);
                    break;
                case UInt64 or Int64:
                    Take(data, ref position, 8);
                    break;
                case WideString:
                    while (BitConverter.ToUInt16(Take(data, ref position, 2)) != 0)
                    {
                    }
                    break;
                default:
                    throw new FormatException($"Unknown value type {type} at {position}.");
            }
        }
    }

    private static byte ReadByte(byte[] data, ref int position) =>
        position < data.Length ? data[position++] : throw new FormatException("The file ends too early.");

    private static ReadOnlySpan<byte> Take(byte[] data, ref int position, int count)
    {
        if (position + count > data.Length)
            throw new FormatException("The file ends too early.");
        var span = data.AsSpan(position, count);
        position += count;
        return span;
    }

    /// <summary>A UTF-8 string ending in 0.</summary>
    private static string ReadKey(byte[] data, ref int position)
    {
        var end = Array.IndexOf(data, (byte)0, position);
        if (end < 0)
            throw new FormatException("A string is never closed.");
        var text = Encoding.UTF8.GetString(data, position, end - position);
        position = end + 1;
        return text;
    }
}
