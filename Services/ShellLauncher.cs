using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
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
    internal static string? PrepareZoxide(string configuredPath, bool packaged)
    {
        try
        {
            string? executable = SearchTools.ResolveBundled("zoxide", configuredPath);
            if (executable is null)
                throw new FileNotFoundException("zoxide.exe was not found.");
            if (!packaged || !string.Equals(executable, SearchTools.BundledExecutablePath("zoxide"), StringComparison.OrdinalIgnoreCase))
                return executable;

            // Use the explicit package data path so PowerShell sees the same file.
            string cache = Path.Combine(Path.GetDirectoryName(AppLog.DirectoryPath)!, "PowerShellZoxide");
            return StageZoxide(executable, cache);
        }
        catch (Exception ex)
        {
            AppLog.Write("zoxide", $"shell stage=prepare failed type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
            return null;
        }
    }

    private static string Sha256(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal static string StageZoxide(string source, string cache, bool useFixedDirectory = false)
    {
        string hash = Sha256(source);
        string directory = useFixedDirectory ? cache : Path.Combine(cache, hash);
        string destination = Path.Combine(directory, "zoxide.exe");
        if (File.Exists(destination) && Sha256(destination) == hash) return destination;

        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source, temporary);
            if (Sha256(temporary) != hash)
                throw new IOException("The staged zoxide executable does not match the bundled file.");
            try { File.Move(temporary, destination, overwrite: true); }
            catch (IOException) when (File.Exists(destination) && Sha256(destination) == hash)
            { /* Another launch staged the same executable. */ }
            return destination;
        }
        finally { File.Delete(temporary); }
    }

    internal static string StartupScript(string directory, string? zoxide, string? failureLog = null)
    {
        string script = "Set-Location -LiteralPath " + Literal(directory) + ";";
        if (!string.IsNullOrEmpty(zoxide))
        {
            script += "$__dirTrailOldPath = $env:PATH;"
                + "try { $__dirTrailInit = (& " + Literal(zoxide) + " init powershell | Out-String);"
                + "if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($__dirTrailInit)) { throw 'zoxide init failed'; };"
                + "$env:PATH = " + Literal(Path.GetDirectoryName(zoxide)!) + " + [IO.Path]::PathSeparator + $env:PATH;"
                + "Invoke-Expression -Command $__dirTrailInit -ErrorAction Stop;"
                + "} catch { $env:PATH = $__dirTrailOldPath;";
            if (failureLog is not null)
                script += "try { $__dirTrailLog = " + Literal(failureLog) + ";"
                    + "[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($__dirTrailLog)) | Out-Null;"
                    + "[IO.File]::AppendAllText($__dirTrailLog, ([DateTimeOffset]::Now.ToString('o') + ' stage=init failed type=' + $_.Exception.GetType().Name + [Environment]::NewLine));"
                    + "} catch {};";
            script += "};";
        }
        return script;
    }
    public static void Open(string directory, string? zoxide, string? configuredPath = null, string? dataDirectory = null)
    {
        string executable = (!string.IsNullOrWhiteSpace(configuredPath) ? configuredPath : FindPowerShell()) ?? throw new FileNotFoundException("PowerShell 7 (pwsh.exe) が見つかりません。PATHを確認してください。");
        string? failureLog = zoxide is null ? null : Path.Combine(AppLog.DirectoryPath,
            $"DirTrail-{DateTime.Now:yyyy-MM-dd}-powershell-p{Environment.ProcessId}.log");
        string script = StartupScript(directory, zoxide, failureLog);
        if (zoxide is not null && dataDirectory is not null) script = "$env:_ZO_DATA_DIR = " + Literal(dataDirectory) + ";" + script;
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        // A visible interactive shell is explicitly requested. Do not redirect its terminal.
        Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true, WorkingDirectory = directory,
            Arguments = "-NoExit -EncodedCommand " + encoded });
    }
}
