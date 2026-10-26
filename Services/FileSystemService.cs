using System.Collections.Generic;
using System.IO;
using DirTrail.Models;

namespace DirTrail.Services;

public class FileSystemService
{
    public IEnumerable<FileItem> GetEntries(string path)
    {
        if (NetworkShares.IsServer(path))
        {
            foreach (var share in NetworkShares.Enumerate(path)) yield return share;
            yield break;
        }
        // Reuse metadata cached by enumeration; never query each path a second time.
        var root = new DirectoryInfo(path);
        foreach (var info in root.EnumerateDirectories())
            if (ReadEntry(info) is { } directory) yield return directory;
        foreach (var info in root.EnumerateFiles())
            if (ReadEntry(info) is { } file) yield return file;
    }

    private static FileItem? ReadEntry(FileSystemInfo info)
    {
        try
        {
            return new FileItem
            {
                Name = info.Name,
                FullPath = info.FullName,
                IsDirectory = info is DirectoryInfo,
                Size = info is FileInfo file ? file.Length : 0,
                Attributes = info.Attributes,
                Created = info.CreationTime,
                Modified = info.LastWriteTime
            };
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
