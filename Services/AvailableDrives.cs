using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static class AvailableDrives
{
    public static async Task<string[]> ReadAsync()
    {
        var drives = DriveInfo.GetDrives();
        var results = await Task.WhenAll(drives.Select(async drive =>
        {
            try { return await DirectoryWork.RunAsync(() => drive.IsReady) ? drive.Name : null; }
            catch (Exception) { return null; }
        }));
        return results.Where(path => path is not null).Cast<string>().OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
