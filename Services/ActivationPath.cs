using System;
using System.Runtime.InteropServices;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace DirTrail.Services;

internal static class ActivationPath
{
    public static string? Read(AppActivationArguments args)
    {
        string? command = args.Data switch
        {
            ICommandLineActivatedEventArgs cli => cli.Operation.Arguments,
            ILaunchActivatedEventArgs launch => launch.Arguments,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(command)) return null;
        IntPtr argv = CommandLineToArgvW("DirTrail.exe " + command, out int count);
        if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            for (int i = 1; i < count; i++)
            {
                string value = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "";
                if (i == 1 && System.IO.Path.GetFileName(value).Equals("DirTrail.exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (System.IO.Path.IsPathFullyQualified(value) && !value.StartsWith("::")) return value;
            }
            return null;
        }
        finally { LocalFree(argv); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
