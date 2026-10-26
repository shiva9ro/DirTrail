using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace DirTrail.Services;

internal static class ShellLauncher
{
    public static string? FindPowerShell()
    {
        string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
        if (File.Exists(installed)) return installed;
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try
            {
                string path = Path.Combine(directory.Trim('"'), "pwsh.exe");
                if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    private static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
    internal static string StartupScript(string directory, string? zoxide)
    {
        string script = "Set-Location -LiteralPath " + Literal(directory) + ";";
        if (!string.IsNullOrEmpty(zoxide))
            script += "$env:PATH = " + Literal(Path.GetDirectoryName(zoxide)!) + " + [IO.Path]::PathSeparator + $env:PATH;"
                + "(& " + Literal(zoxide) + " init powershell | Out-String) | Invoke-Expression;";
        return script;
    }
    public static void Open(string directory, string? zoxide, string? configuredPath = null)
    {
        string executable = (!string.IsNullOrWhiteSpace(configuredPath) ? configuredPath : FindPowerShell()) ?? throw new FileNotFoundException("PowerShell 7 (pwsh.exe) が見つかりません。PATHを確認してください。");
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(StartupScript(directory, zoxide)));
        // A visible interactive shell is explicitly requested. Do not redirect its terminal.
        Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true, WorkingDirectory = directory,
            Arguments = "-NoExit -EncodedCommand " + encoded });
    }
}
