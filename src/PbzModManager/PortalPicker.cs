using Tmds.DBus.Protocol;
using UEManager.Core;

namespace PbzModManager;

/// <summary>
/// The desktop's own file dialog through the freedesktop portal (org.freedesktop.portal.FileChooser): Nautilus's on
/// GNOME and niri, Dolphin's on KDE. Avalonia asks the portal itself, but always names its X11 window as the dialog's
/// parent ("x11:…"); under a Wayland compositor such as niri, Nautilus crashes on that, so every dialog came back
/// empty. This asks without a parent, which every portal accepts.
/// </summary>
internal static class PortalPicker
{
    private const string Portal = "org.freedesktop.portal.Desktop";
    private const string PortalPath = "/org/freedesktop/portal/desktop";

    /// <summary>
    /// The chosen file or folder; an empty list when the player cancelled; null when the portal is not there or failed,
    /// so another dialog can be used instead.
    /// </summary>
    public static async Task<IReadOnlyList<string>?> PickAsync(string title, bool folder, IReadOnlyList<(string Name, string[] Patterns)> filters)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("PBZMM_FILE_DIALOG") == "gtk")
            return null;
        try
        {
            using var connection = new Connection(Address.Session!);
            await connection.ConnectAsync();

            // The portal answers on a Request object whose path follows from our bus name and a token we choose, so
            // the answer is watched for before the question is asked and cannot be missed.
            var token = "pbzmm" + Guid.NewGuid().ToString("N");
            var sender = connection.UniqueName!.TrimStart(':').Replace('.', '_');
            var request = $"{PortalPath}/request/{sender}/{token}";
            var answer = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rule = new MatchRule
            {
                Type = MessageType.Signal,
                Sender = Portal,
                Path = request,
                Interface = "org.freedesktop.portal.Request",
                Member = "Response",
            };
            using var watch = await connection.AddMatchAsync(rule,
                (Message message, object? _) =>
                {
                    var reader = message.GetBodyReader();
                    var code = reader.ReadUInt32();
                    return (code, ReadDictionary(ref reader));
                },
                (Exception? error, (uint Code, Dictionary<string, VariantValue> Results) value, object? _, object? _) =>
                {
                    if (error is not null)
                        answer.TrySetException(error);
                    else
                        answer.TrySetResult(value);
                },
                null, null, emitOnCapturedContext: false, ObserverFlags.None);

            var options = new Dictionary<string, VariantValue>
            {
                ["handle_token"] = VariantValue.String(token),
                ["modal"] = VariantValue.Bool(true),
                ["multiple"] = VariantValue.Bool(false),
            };
            if (folder)
                options["directory"] = VariantValue.Bool(true);
            else if (filters.Count > 0)
            {
                // a(sa(us)): each filter a name and its glob patterns (kind 0).
                var list = new Array<Struct<string, Array<Struct<uint, string>>>>();
                foreach (var (name, patterns) in filters)
                    list.Add(Struct.Create(name, new Array<Struct<uint, string>>(patterns.Select(p => Struct.Create(0u, p)))));
                options["filters"] = list.AsVariantValue();
            }

            await connection.CallMethodAsync(OpenFileMessage(connection, title, options), (Message message, object? _) => message.GetBodyReader().ReadObjectPath(), null);

            var (code, results) = await answer.Task;
            // 0 chosen, 1 cancelled, 2 the dialog failed (as when the file manager behind the portal crashed).
            if (code == 1)
                return [];
            if (code != 0)
            {
                Log.Warn($"The desktop's file dialog failed (portal answer {code}); the built-in one is used.");
                return null;
            }
            return results.TryGetValue("uris", out var uris)
                ? uris.GetArray<string>().Select(uri => new Uri(uri).LocalPath).ToList()
                : [];
        }
        catch (Exception ex)
        {
            Log.Warn($"The desktop's file dialog could not be used: {ex.Message}");
            return null;
        }
    }

    /// <summary>OpenFile(parent_window "", title, options): no parent, so no file manager trips over an X11 window.</summary>
    private static MessageBuffer OpenFileMessage(Connection connection, string title, Dictionary<string, VariantValue> options)
    {
        var writer = connection.GetMessageWriter();
        writer.WriteMethodCallHeader(Portal, PortalPath, "org.freedesktop.portal.FileChooser", "OpenFile", "ssa{sv}");
        writer.WriteString("");
        writer.WriteString(title);
        var dictionary = writer.WriteArrayStart(DBusType.Struct);
        foreach (var (key, value) in options)
        {
            writer.WriteStructureStart();
            writer.WriteString(key);
            writer.WriteVariant(value);
        }
        writer.WriteArrayEnd(dictionary);
        var message = writer.CreateMessage();
        writer.Dispose();
        return message;
    }

    private static Dictionary<string, VariantValue> ReadDictionary(ref Reader reader)
    {
        var values = new Dictionary<string, VariantValue>();
        var end = reader.ReadArrayStart(DBusType.Struct);
        while (reader.HasNext(end))
            values[reader.ReadString()] = reader.ReadVariantValue();
        return values;
    }
}
