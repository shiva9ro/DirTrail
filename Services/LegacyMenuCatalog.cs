using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DirTrail.Services;

// Discovery only: never instantiates COM extensions or executes registered commands.
internal static class LegacyMenuCatalog
{
    internal sealed record Result(MenuCandidate[] Commands, string[] DynamicExtensions, int Skipped);
    internal static Task<Result> ReadAsync() => Task.Run(() => Read(Registry.ClassesRoot));
    internal static Result Read(RegistryKey root)
    {
        var commands = new Dictionary<string, MenuCandidate>(StringComparer.OrdinalIgnoreCase);
        var handlers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int skipped = 0;
        void ReadType(string path)
        {
            try
            {
                using var shell = root.OpenSubKey(path + @"\shell");
                if (shell is not null)
                    foreach (string verb in shell.GetSubKeyNames())
                    {
                        using var key = shell.OpenSubKey(verb);
                        if (key is null || key.GetValueNames().Any(n => n.Equals("LegacyDisable", StringComparison.OrdinalIgnoreCase)
                            || n.Equals("ProgrammaticAccessOnly", StringComparison.OrdinalIgnoreCase))) continue;
                        // Cascades need their live IContextMenu to determine canonical child verbs.
                        if (key.GetValue("SubCommands") is not null || key.GetValue("ExtendedSubCommandsKey") is not null) continue;
                        using var command = key.OpenSubKey("command");
                        if (command is null && key.GetValue("ExplorerCommandHandler") is null) continue;
                        string title = Title(key.GetValue("MUIVerb") as string ?? key.GetValue("") as string, verb);
                        commands.TryAdd(verb, new MenuCandidate(verb, title));
                    }
                using var extensions = root.OpenSubKey(path + @"\shellex\ContextMenuHandlers");
                if (extensions is null) return;
                foreach (string name in extensions.GetSubKeyNames())
                {
                    using var key = extensions.OpenSubKey(name);
                    string id = key?.GetValue("") as string ?? name;
                    if (!Guid.TryParse(id, out var clsid)) continue;
                    using var registration = root.OpenSubKey(@"CLSID\" + clsid.ToString("B"));
                    handlers.TryAdd(clsid.ToString("D"), Title(registration?.GetValue("") as string, name));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            { skipped++; }
        }
        foreach (string type in root.GetSubKeyNames()) ReadType(type);
        // These association containers are nested rather than top-level ProgIDs.
        foreach (string container in new[] { "SystemFileAssociations", "Applications" })
        {
            using var key = root.OpenSubKey(container);
            if (key is not null) foreach (string name in key.GetSubKeyNames()) ReadType(container + @"\" + name);
        }
        return new(commands.Values.OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToArray(),
            handlers.Values.Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray(), skipped);
    }
    private static string Title(string? text, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (text.StartsWith("@", StringComparison.Ordinal))
        {
            var buffer = new StringBuilder(1024);
            if (SHLoadIndirectString(text, buffer, (uint)buffer.Capacity, IntPtr.Zero) != 0) return fallback;
            text = buffer.ToString();
        }
        return text.Replace("&&", "\0").Replace("&", "").Replace("\0", "&");
    }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, uint size, IntPtr reserved);
}
