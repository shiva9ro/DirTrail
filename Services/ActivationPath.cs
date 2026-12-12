using System;
using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace DirTrail.Services;

internal static class ActivationPath
{
    public static (string? OpenPath, string? DataDirectory) Read(AppActivationArguments args, bool startup = false)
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
            return (parsed.OpenPath ?? process.OpenPath, parsed.DataDirectory ?? process.DataDirectory);
        }
        finally { LocalFree(argv); }
    }

    private static (string? OpenPath, string? DataDirectory) Parse(string[] args)
    {
        string? openPath = null, dataDirectory = null;
        for (int i = 1; i < args.Length; i++)
        {
            string value = args[i];
            if (value.Equals("--data-dir", StringComparison.OrdinalIgnoreCase))
            {
                if (dataDirectory is not null || ++i >= args.Length || !System.IO.Path.IsPathFullyQualified(args[i]))
                    throw new ArgumentException("--data-dir requires one absolute directory path.");
                dataDirectory = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(args[i]));
                continue;
            }
            if (i == 1 && System.IO.Path.GetFileName(value).Equals("DirTrail.exe", StringComparison.OrdinalIgnoreCase)) continue;
            if (System.IO.Path.IsPathFullyQualified(value) && !value.StartsWith("::")) openPath ??= value;
        }
        return (openPath, dataDirectory);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
