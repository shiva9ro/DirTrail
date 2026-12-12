using System;
using System.IO;

namespace DirTrail.Services;

internal static class AppDataPaths
{
    internal static string? OverrideDirectory { get; private set; }
    internal static string DirectoryPath => OverrideDirectory ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DirTrail");

    internal static void Initialize(string? directory)
    {
        if (directory is null) return;
        Directory.CreateDirectory(directory);
        OverrideDirectory = directory;
    }
}
