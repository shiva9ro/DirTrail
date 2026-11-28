namespace DirTrail.Services;

// The console benchmark has no WinUI application-data context.
internal static class AppLog
{
    internal static bool DetailedLogging => false;
    internal static string DirectoryPath => Path.GetTempPath();
    internal static void Write(string category, string message, Exception? error = null) { }
}
