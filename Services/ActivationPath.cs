using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace DirTrail.Services;

internal sealed record ExternalOpenRequest(string Path, Guid? Id, string[] Selection, bool SelectionUpdate = false);

internal static class ActivationPath
{
    public static (ExternalOpenRequest? Request, string? DataDirectory) Read(AppActivationArguments args, bool startup = false)
    {
        string? command = args.Data switch
        {
            ICommandLineActivatedEventArgs cli => cli.Operation.Arguments,
            ILaunchActivatedEventArgs launch => launch.Arguments,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(command))
            return startup ? Parse(Environment.GetCommandLineArgs()) : default;
        IntPtr argv = CommandLineToArgvW("DirTrail.exe " + command, out int count);
        if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            var values = new string[count];
            for (int i = 0; i < count; i++)
                values[i] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
            var parsed = Parse(values);
            if (!startup) return parsed;
            var process = Parse(Environment.GetCommandLineArgs());
            return (parsed.Request ?? process.Request, parsed.DataDirectory ?? process.DataDirectory);
        }
        finally { LocalFree(argv); }
    }

    private static (ExternalOpenRequest? Request, string? DataDirectory) Parse(string[] args)
    {
        string? openPath = null, dataDirectory = null;
        Guid? id = null;
        bool update = false;
        var selection = new List<string>();
        for (int i = 1; i < args.Length; i++)
        {
            string value = args[i];
            if (value.Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (dataDirectory is not null || ++i >= args.Length || !Path.IsPathFullyQualified(args[i]))
                    throw new ArgumentException("--data-dir requires one absolute directory path.");
                dataDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[i]));
            }
            else if (value is "--open" or "--select")
            {
                if (++i >= args.Length || !Path.IsPathFullyQualified(args[i]))
                    throw new ArgumentException(value + " requires an absolute path.");
                if (value == "--open") openPath ??= args[i];
                else selection.Add(args[i]);
            }
            else if (value == "--request")
            {
                if (++i >= args.Length || !Guid.TryParse(args[i], out Guid parsed))
                    throw new ArgumentException("Invalid external request ID.");
                id = parsed;
            }
            else if (value == "--selection-update") update = true;

            else if (value == "--recycle") openPath ??= "--recycle";
            else if (i == 1 && Path.GetFileName(value).Equals("DirTrail.exe", StringComparison.OrdinalIgnoreCase)) continue;
            else if (Path.IsPathFullyQualified(value) && !value.StartsWith("::")) openPath ??= value;
        }
        if (openPath is null) return (null, dataDirectory);
        if (update && id is null) throw new ArgumentException("Selection update requires a request ID.");
        string[] selected = openPath == "--recycle" ? [] : selection.Where(path =>
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ""),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(openPath)), StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return (new(openPath, id, selected, update), dataDirectory);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
