using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Windows.ApplicationModel;
using Windows.Storage;

namespace DirTrail.Services;

internal static class PowerShellZoxideProfile
{
    internal static string DataDirectory =>
        AppDataPaths.OverrideDirectory is { } directory ? Path.Combine(directory, "zoxide") :
        Environment.GetEnvironmentVariable("_ZO_DATA_DIR") is { Length: > 0 } configured
            ? configured
            : Path.GetFullPath(Path.Combine(SearchTools.UserToolsDirectory, "..", "..", "zoxide"));

    private static string Executable => Path.Combine(ApplicationData.Current.LocalFolder.Path,
        "PowerShellZoxide", "Current", "zoxide.exe");

    internal static void Refresh()
    {
        if (File.Exists(Executable)) StageExecutable();
    }

    private static string StageExecutable()
    {
        string source = SearchTools.BundledExecutablePath("zoxide");
        return ShellLauncher.StageZoxide(source, Path.GetDirectoryName(Executable)!, useFixedDirectory: true);
    }

    internal static bool ReadEnabled()
    {
        string result = Path.Combine(ApplicationData.Current.LocalFolder.Path, $"zoxide-status-{Guid.NewGuid():N}.txt");
        try
        {
            Run("Status", result);
            return bool.Parse(File.ReadAllText(result));
        }
        finally { File.Delete(result); }
    }

    internal static void SetEnabled(bool enabled) => Run(enabled ? "Enable" : "Disable");

    private static void Run(string action, string? result = null)
    {
        string shell = ShellLauncher.FindPowerShell() ?? throw new FileNotFoundException("PowerShell 7 (pwsh.exe)");
        string source = Path.Combine(AppContext.BaseDirectory, "Set-PowerShellZoxide.ps1");
        string script = Path.Combine(ApplicationData.Current.LocalFolder.Path, $"Set-PowerShellZoxide-{Guid.NewGuid():N}.ps1");
        string family = Package.Current.Id.FamilyName;
        static string Literal(string value) => "'" + value.Replace("'", "''") + "'";
        string command = $"$ErrorActionPreference = 'Stop'; & {Literal(script)} -Action {action} -PackageFamily {Literal(family)}";
        if (action == "Enable")
            command += $" -Executable {Literal(StageExecutable())} -DataDirectory {Literal(Path.GetFullPath(DataDirectory))}";
        if (result is not null) command += $" -ResultPath {Literal(result)}";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(command));
        try
        {
            File.Copy(source, script);
            using var process = Process.Start(new ProcessStartInfo(shell, "-NoProfile -NonInteractive -EncodedCommand " + encoded)
            {
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            }) ?? throw new InvalidOperationException("PowerShell 7");
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"PowerShell profile (exit {process.ExitCode})");
        }
        finally { File.Delete(script); }
    }
}
