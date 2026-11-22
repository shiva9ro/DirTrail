using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

internal static class Hardware
{
    public static string? CpuName() =>
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "ProcessorNameString", null)?.ToString() ??
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "Identifier", null)?.ToString();

    public static ulong? PhysicalMemory() =>
        GetPhysicallyInstalledSystemMemory(out ulong kib) ? kib * 1024 : null;

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kib);

    public static object[] Storage() => DriveInfo.GetDrives().Select<DriveInfo, object>(drive =>
    {
        try { return new { drive.Name, Type = drive.DriveType.ToString(), drive.DriveFormat, drive.TotalSize, drive.AvailableFreeSpace }; }
        catch (IOException) { return new { drive.Name, Type = drive.DriveType.ToString() }; }
        catch (UnauthorizedAccessException) { return new { drive.Name, Type = drive.DriveType.ToString() }; }
    }).ToArray();

    public static object? Smb()
    {
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
                "Get-SmbConnection -ErrorAction Stop | Select-Object ServerName,ShareName,Dialect,Encrypted,Signed,NumOpens | ConvertTo-Json -Compress" })
                start.ArgumentList.Add(arg);
            using var process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill(entireProcessTree: true);
                return new { error = "Get-SmbConnection timed out" };
            }
            if (process.ExitCode != 0) return new { error = stderr.GetAwaiter().GetResult().Trim() };
            string json = stdout.GetAwaiter().GetResult();
            if (string.IsNullOrWhiteSpace(json)) return null;
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (Exception ex) { return new { error = ex.Message }; }
    }

    public static string? PeMachine(string path)
    {
        if (!File.Exists(path)) return null;
        using var reader = new BinaryReader(File.OpenRead(path));
        if (reader.BaseStream.Length < 64 || reader.ReadUInt16() != 0x5A4D) return null;
        reader.BaseStream.Position = 0x3C;
        int offset = reader.ReadInt32();
        if (offset < 0 || offset > reader.BaseStream.Length - 6) return null;
        reader.BaseStream.Position = offset;
        if (reader.ReadUInt32() != 0x4550) return null;
        return reader.ReadUInt16() switch
        {
            0xAA64 => "ARM64", 0xA641 => "ARM64EC", 0xA64E => "ARM64X",
            0x8664 => "x64", 0x014C => "x86", ushort machine => $"0x{machine:X4}"
        };
    }
}
