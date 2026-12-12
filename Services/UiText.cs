using System;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Text.Json;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal static partial class UiText
{
    // State values remain stable in services and logs; translate only their display.
    internal static string StateLabel(string state) => state switch
    {
        "対象なし" => Get("StateNoTargets"),
        "未設定" => Get("StateNotConfigured"),
        "待機中" => Get("StateWaiting"),
        "検索中" => Get("Searching"),
        "完了" => Get("StateCompleted"),
        "一部未完了" => Get("StateIncomplete"),
        "準備中" => Get("Preparing"),
        "処理中" => Get("StateRunning"),
        "失敗" => Get("StateFailed"),
        "一部失敗" => Get("StatePartialFailure"),
        "中断" => Get("StateCanceled"),
        _ => state
    };

    // Only for built-in commands, never Windows shell extension labels.
    internal static string MenuLabel(string label) => label switch
    {
        "開く (Enter)" => Get("MenuOpen"),
        ContextMenuLayout.OpenWithLabel => Get("MenuOpenWith"),
        "新しいタブで開く" => Get("MenuTab"),
        "プロパティ (Alt+Enter)" => Get("MenuProperties"),
        "コピー (Ctrl+C)" => Get("MenuCopy"),
        "切り取り (Ctrl+X)" => Get("MenuCut"),
        "この場所に貼り付け (Ctrl+V)" => Get("MenuPaste"),
        "名前の変更 (F2)" => Get("MenuRename"),
        "削除 (Delete)" => Get("MenuDelete"),
        "パスのコピー (Ctrl+Shift+C)" => Get("MenuPath"),
        "ファイル名のコピー" => Get("MenuNames"),
        "反対のペインへコピー" => Get("MenuOtherCopy"),
        "反対のペインへ移動" => Get("MenuOtherMove"),
        "現在のフォルダーのパスをコピー" => Get("MenuFolderPath"),
        "新規作成" => Get("New"),
        "プレビュー" => Get("Preview"),
        "フォルダー容量を取得" => Get("MenuFolderSize"),
        "現在の場所をツリーに表示" => Get("MenuRevealTree"),
        _ => label
    };

    internal static string OperationLabel(string title) => title switch
    {
        "コピー" => Get("Copy"),
        "移動" => Get("Move"),
        "削除" => Get("Delete"),
        "名前の変更" => Get("Rename"),
        "新規作成" => Get("New"),
        "端末内の名前変更" => Get("DeviceRename"),
        "端末から完全削除" => Get("DeviceDelete"),
        "端末へコピー" => Get("DeviceCopyTo"),
        "端末からコピー" => Get("DeviceCopyFrom"),
        _ => title
    };

    internal static string DateGroupTitle(int bucket) => bucket switch
    {
        0 => Get("DateFuture"),
        1 => Get("DateToday"),
        2 => Get("DateYesterday"),
        3 => Get("DateThisWeek"),
        4 => Get("DateLastWeek"),
        5 => Get("DateThisMonth"),
        6 => Get("DateLastMonth"),
        7 => Get("DateThisYear"),
        8 => Get("DateLastYear"),
        9999 => Get("DateUnknown"),
        _ => Format("DateYear", 10000 - bucket)
    };

    internal static string SearchMatchLabel(SearchResult result) => Get(result.NameMatched && result.ContentMatched
        ? "MatchNameContents" : result.ContentMatched ? "MatchContents" : "MatchName");

    private static readonly ResourceManager Resources = new("DirTrail.Localization.Strings", typeof(UiText).Assembly);
    internal static CultureInfo Language { get; private set; } = Resolve("", CultureInfo.CurrentUICulture.Name);
    internal static CultureInfo Resolve(string? preference, string systemLanguage) =>
        CultureInfo.GetCultureInfo((preference is "ja" or "en" ? preference : systemLanguage)
            .StartsWith("ja", StringComparison.OrdinalIgnoreCase) ? "ja" : "en");
    internal static string Get(string key) => Resources.GetString(key, Language)
        ?? throw new InvalidOperationException("Missing UI resource: " + key);
    internal static string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, Get(key), values);

    internal static async Task InitializeAsync()
    {
        string preference = "";
        string path = Path.Combine(AppDataPaths.DirectoryPath, "settings.json");
        try
        {
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                if (document.RootElement.TryGetProperty("UiLanguage", out var value) && value.ValueKind == JsonValueKind.String)
                    preference = value.GetString() ?? "";
            }
        }
        catch (Exception ex) { AppLog.Write("localization", "Language preference could not be read: " + ex.Message); }
        var systemLanguages = Windows.System.UserProfile.GlobalizationPreferences.Languages;
        Language = Resolve(preference, systemLanguages.Count > 0 ? systemLanguages[0] : CultureInfo.CurrentUICulture.Name);
        // Do not change CurrentCulture: date/number formatting and filesystem behavior remain unchanged.
        const int NoPackageIdentity = unchecked((int)0x80073D54);
        try
        {
            Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Language.Name;
        }
        catch (InvalidOperationException ex) when (ex.HResult == NoPackageIdentity)
        {
            // Unpackaged launches still use Language for DirTrail's own resources.
        }
    }
}
