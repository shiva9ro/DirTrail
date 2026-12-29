using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record AppPreferences
{
    public string UiLanguage { get; init; } = "";
    public int HomeFolders { get; init; } = 127;
    public bool LeaveAppRunning { get; init; } = true;
    public bool FileDialogAutoShowEnabled { get; init; }
    // Only profiles that cannot register with Windows use this local capture preference.
    public bool ExplorerTakeoverEnabled { get; init; }
    public bool RecordHistory { get; init; } = true;
    public int HistoryLimit { get; init; } = 100;
    public string HistoryExcludedPaths { get; init; } = "";
    public bool RememberFolderViews { get; init; } = true;
    public bool ShowFileExtensions { get; init; } = true;
    public int CompletedOperationLimit { get; init; } = 20;
    public int LogRetentionDays { get; init; } = 7;
    public bool DetailedLogging { get; init; }
    public string PowerShellPath { get; init; } = "";
    public string FolderAppName { get; init; } = "VS Code";
    public string FolderAppPath { get; init; } = "";
    public string FolderAppArguments { get; init; } = "";
    public bool DualPane { get; init; } = true;
    public bool RestoreSession { get; init; } = true;
    public bool RestoreWindow { get; init; } = true;
    public WindowPlacementSettings? WindowPlacement { get; init; }
    public bool PreviewVisible { get; init; }
    public double PreviewWidth { get; init; } = 320;
    public double SidebarWidth { get; init; } = 220;
    public bool SidebarVisible { get; init; } = true;
    public string LeftStart { get; init; } = "";
    public string RightStart { get; init; } = "";
    public string LastLeft { get; init; } = "";
    public string LastRight { get; init; } = "";
    public string LeftTabs { get; init; } = "";
    public string RightTabs { get; init; } = "";
    public bool LeftActive { get; init; } = true;
    public bool LocalSearchContents { get; init; }
    public bool LocalSearchRecursive { get; init; } = true;
    public bool NetworkSearchContents { get; init; }
    public bool NetworkSearchRecursive { get; init; }
    public SearchConditions? LocalSearchConditions { get; init; }
    public SearchConditions? NetworkSearchConditions { get; init; }
    public int LocalSearchMode { get; init; } = -1;
    public int NetworkSearchMode { get; init; } = -1;
    public string ContentSearchExcludedExtensions { get; init; } = "jpg;jpeg;jpe;jfif;png;gif;bmp;tif;tiff;webp;heic;heif;avif;ico;mp4;m4v;mkv;avi;mov;wmv;mpeg;mpg;webm;mp3;wav;flac;aac;m4a;ogg;wma;exe;dll;sys;pdb;zip;7z;rar;gz;bz2;xz;tar;iso;msi;msix;msixbundle;appx;appxbundle";
    public int LocalSearchParallelism { get; init; } = SearchOptions.MaxEnumerationParallelism;
    public int NetworkSearchParallelism { get; init; } = SearchOptions.MaxEnumerationParallelism;
    public bool LocalSearchPreferRipgrep { get; init; }
    public bool NetworkSearchPreferRipgrep { get; init; }
    public int SearchTimeoutSeconds { get; init; } = 30;
    public string RipgrepPath { get; init; } = "";
    public bool ZoxideEnabled { get; init; }
    public bool ZoxideRecordVisits { get; init; }
    public bool ZoxideSharingTipShown { get; init; }
    public string ZoxidePath { get; init; } = "";
    public string[] PinnedLegacyVerbs { get; init; } = Array.Empty<string>();
    public System.Collections.Generic.Dictionary<string, string> PinnedLegacyLabels { get; init; } = new();
    public bool ShowLegacyShellMenu { get; init; }
    public bool ShowModernShellMenu { get; init; } = true;
    public string ContextMenuCommands { get; init; } = ContextMenuLayout.DefaultOrder;
    public string NewItemOrder { get; init; } = "";
    public string HiddenModernCommands { get; init; } = "";
    public string ModernCommandOrder { get; init; } = "";

    public string StartPath(bool left)
    {
        string path = RestoreSession ? (left ? LastLeft : LastRight) : (left ? LeftStart : RightStart);
        return string.IsNullOrWhiteSpace(path) || path == "--recycle" ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : path;
    }
}

internal sealed record StartupPreferences(AppPreferences Preferences, string LanguagePreference,
    Exception? Error = null, Exception? LanguageError = null);

internal sealed class AppPreferencesStore
{
    private readonly string _file;
    private readonly SemaphoreSlim _gate = new(1);
    public AppPreferencesStore(string file) => _file = file;
    private async Task<string?> ReadAsync()
        => File.Exists(_file) ? await File.ReadAllTextAsync(_file).ConfigureAwait(false) : null;

    private static AppPreferences Deserialize(string? text)
    {
        if (text is null) return new();
        return JsonSerializer.Deserialize<AppPreferences>(text)
            ?? throw new InvalidDataException("設定ファイルを読み取れません。");
    }

    public async Task<AppPreferences> LoadAsync() => Deserialize(await ReadAsync());

    internal async Task<StartupPreferences> LoadForStartupAsync()
    {
        string? text = null;
        try
        {
            text = await ReadAsync().ConfigureAwait(false);
            var preferences = Deserialize(text);
            return new(preferences, preferences.UiLanguage ?? "");
        }
        catch (Exception error)
        {
            // Keep an explicit language even when another setting is invalid.
            // Only the exceptional path parses the already-read JSON again.
            string language = "";
            Exception? languageError = error;
            if (text is not null)
            {
                try
                {
                    using var document = JsonDocument.Parse(text);
                    if (document.RootElement.TryGetProperty("UiLanguage", out var value)
                        && value.ValueKind == JsonValueKind.String)
                        language = value.GetString() ?? "";
                    languageError = null;
                }
                catch (Exception ex) { languageError = ex; }
            }
            // Preserve the previous fallback retention limit after a failed settings
            // read. A corrupt profile is not a new profile.
            return new(new AppPreferences { HistoryLimit = 1000 }, language, error, languageError);
        }
    }

    public async Task SaveAsync(AppPreferences settings)
    {
        await _gate.WaitAsync();
        try
        {
            await Task.Run(async () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(settings));
                    File.Move(temporary, _file, true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            });
        }
        finally { _gate.Release(); }
    }
}
