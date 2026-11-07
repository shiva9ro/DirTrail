using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

internal static class FolderAppLauncher
{
    internal static string? FindVSCode()
    {
        foreach (string root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + @"\Programs",
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            string path = Path.Combine(root, "Microsoft VS Code", "Code.exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    // Parse the template BEFORE substitution so spaces, quotes and trailing slashes in the folder stay data.
    internal static string[] ExpandArguments(string template, string folder)
    {
        if (string.IsNullOrWhiteSpace(template)) return new[] { folder };
        if (!template.Contains("{folder}", StringComparison.Ordinal))
            throw new ArgumentException("起動引数には {folder} を含めてください。空欄ならフォルダーパスを渡します。");
        IntPtr argv = CommandLineToArgvW("app " + template, out int count);
        if (argv == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            var result = new List<string>();
            for (int i = 1; i < count; i++)
                result.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size)) ?? "").Replace("{folder}", folder));
            return result.ToArray();
        }
        finally { LocalFree(argv); }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string template, string folder)
    {
        executable = Environment.ExpandEnvironmentVariables(executable.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(executable) || !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("実行ファイル（.exe）のフルパスを指定してください。");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, WorkingDirectory = folder };
        foreach (string argument in ExpandArguments(template, folder)) start.ArgumentList.Add(argument);
        return start;
    }

    internal static void Open(string executable, string template, string folder)
    {
        if (string.IsNullOrWhiteSpace(executable))
            executable = FindVSCode() ?? throw new FileNotFoundException("VS Codeが見つかりません。設定の「外部アプリ」で実行ファイルを指定してください。");
        using var process = Process.Start(CreateStartInfo(executable, template, folder));
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
