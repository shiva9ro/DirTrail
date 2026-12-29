namespace DirTrail.Services;

// The console benchmark has no WinUI application-data context.
internal static class AppLog
{
    internal static bool DetailedLogging => false;
    internal static string DirectoryPath => Path.GetTempPath();
    internal static void Write(string category, string message, Exception? error = null) { }
}

// Console harness does not load WinUI localized resources.
internal static class UiText
{
    internal static string Get(string key) => key;
    internal static string Format(string key, params object[] values) => key + ": " + string.Join(", ", values);
}
