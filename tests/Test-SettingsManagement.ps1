$ErrorActionPreference = 'Stop'
$files = 'Services/SettingsPreferenceUpdate.cs','Services/WindowPlacementSettings.cs','Services/AppPreferences.cs','Services/SearchConditions.cs','Services/ContextMenuLayout.cs','Services/HistoryPreferences.cs','Services/VisitHistory.cs','Services/FolderViewSettings.cs','Services/AppDataPaths.cs','Models/FileItem.cs'
$source = ($files | ForEach-Object {
    $s = Get-Content (Join-Path $PSScriptRoot "../$_") -Raw
    $m = [regex]::Match($s, 'namespace ([\w.]+);')
    'namespace ' + $m.Groups[1].Value + ' {' + $s.Remove($m.Index,$m.Length) + '}'
}) -join "`n"
$searchSource = Get-Content -LiteralPath "$PSScriptRoot/../Services/FileSearch.Coordinator.cs" -Raw
$searchTypes = [regex]::Match($searchSource, '(?ms)^internal enum SearchMode\b.*?(?=^internal static partial class FileSearch\b)').Value
$source += "`nnamespace DirTrail.Services { $searchTypes }"
$checks = @"
namespace DirTrail.Services {
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
public static class SettingsManagementChecks {
static void Check(bool value,string label) { if(!value) throw new Exception(label); }
public static async Task Run(string root) {
Directory.CreateDirectory(root);
var store = new AppPreferencesStore(Path.Combine(root,"settings.json"));
var defaults = await store.LoadAsync();
Check(defaults.LeaveAppRunning,"Background default");
Check(defaults.SidebarVisible,"Sidebar default shown");
Check(defaults.HistoryLimit == 100 && defaults.HistoryLimit == VisitHistory.Capacity, "Default history retention must be 100");
var missingStartup = await store.LoadForStartupAsync();
Check(missingStartup.Error is null && missingStartup.LanguageError is null &&
    missingStartup.LanguagePreference == "" && missingStartup.Preferences.RestoreSession && missingStartup.Preferences.DualPane &&
    missingStartup.Preferences.HistoryLimit == 100,
    "Missing startup settings use writable defaults");
var startupPath = Path.Combine(root,"startup-settings.json");
var startupStore = new AppPreferencesStore(startupPath);
foreach (var language in new[] { "", "ja", "en" }) {
    await startupStore.SaveAsync(defaults with { UiLanguage = language, DualPane = false, SidebarWidth = 280, HistoryLimit = 1000 });
    var startup = await startupStore.LoadForStartupAsync();
    Check(startup.Error is null && startup.LanguageError is null && startup.LanguagePreference == language &&
        startup.Preferences.UiLanguage == language && !startup.Preferences.DualPane && startup.Preferences.SidebarWidth == 280 &&
        startup.Preferences.HistoryLimit == 1000,
        "Startup settings and language roundtrip");
}
var invalidSetting = "{\"UiLanguage\":\"en\",\"DualPane\":123}";
File.WriteAllText(startupPath,invalidSetting);
var recovered = await startupStore.LoadForStartupAsync();
Check(recovered.Error is not null && recovered.LanguageError is null && recovered.LanguagePreference == "en" &&
    recovered.Preferences.DualPane && recovered.Preferences.HistoryLimit == 1000 && File.ReadAllText(startupPath) == invalidSetting,
    "Invalid setting preserves valid language and leaves file untouched");
foreach (var invalidJson in new[] { "{", "null" }) {
    File.WriteAllText(startupPath,invalidJson);
    var broken = await startupStore.LoadForStartupAsync();
    Check(broken.Error is not null && broken.LanguageError is not null && broken.LanguagePreference == "" &&
        broken.Preferences.DualPane && File.ReadAllText(startupPath) == invalidJson,
        "Malformed or null startup settings preserve file and use defaults");
}
File.WriteAllText(startupPath,"{\"UiLanguage\":123}");
var invalidLanguage = await startupStore.LoadForStartupAsync();
Check(invalidLanguage.Error is not null && invalidLanguage.LanguageError is null && invalidLanguage.LanguagePreference == "",
    "Invalid language setting uses system language and reports settings failure");
var legacySidebarPath = Path.Combine(root,"legacy-sidebar.json");
File.WriteAllText(legacySidebarPath,"{\"SidebarWidth\":280}");
var legacySidebar = await new AppPreferencesStore(legacySidebarPath).LoadAsync();
Check(legacySidebar.SidebarVisible && legacySidebar.SidebarWidth==280,"Older settings preserve visible sidebar and saved width");
Check(defaults.RecordHistory && defaults.RememberFolderViews && defaults.ShowFileExtensions,"Defaults");
var edited=defaults with { RecordHistory=false, HistoryLimit=2000, HistoryExcludedPaths=@"\\server\share\private", ShowFileExtensions=false, RememberFolderViews=false, CompletedOperationLimit=30, LogRetentionDays=14, DetailedLogging=true, PowerShellPath=@"C:\tools\pwsh.exe" };
await store.SaveAsync(edited);
var loaded=await store.LoadAsync();
await store.SaveAsync(loaded with { SidebarVisible = false, SidebarWidth = 275 });
var hiddenSidebar=await store.LoadAsync();
Check(!hiddenSidebar.SidebarVisible && hiddenSidebar.SidebarWidth == 275,"Sidebar visibility and saved width roundtrip");
var previous = defaults with { LastLeft = @"C:\before", SidebarWidth = 200 };
var attempted = previous with { ShowFileExtensions = false };
var concurrent = attempted with { LastLeft = @"C:\after", SidebarWidth = 300, SidebarVisible = false };
var rolledBack = SettingsPreferenceUpdate.Rollback(concurrent, previous, attempted);
Check(rolledBack.ShowFileExtensions && rolledBack.LastLeft == @"C:\after" && rolledBack.SidebarWidth == 300 && !rolledBack.SidebarVisible, "Rollback overwrote concurrent navigation/layout");
var newer = attempted with { HistoryLimit = 700 };
var changedLimit = previous with { HistoryLimit = 500 };
Check(SettingsPreferenceUpdate.Rollback(newer, previous, changedLimit).HistoryLimit == 700, "Rollback overwrote newer setting");
Check(loaded.HistoryLimit==2000 && !loaded.RecordHistory && !loaded.ShowFileExtensions && !loaded.RememberFolderViews && loaded.CompletedOperationLimit==30 && loaded.LogRetentionDays==14 && loaded.DetailedLogging && loaded.PowerShellPath==edited.PowerShellPath,"Roundtrip");
Check(HistoryPreferences.IsExcluded(@"\\SERVER\share\private\child",edited.HistoryExcludedPaths),"UNC descendant");
Check(!HistoryPreferences.IsExcluded(@"\\server\share\private2",edited.HistoryExcludedPaths),"Sibling prefix");
Check(HistoryPreferences.IsExcluded(@"C:\data\a",@"C:\"),"Drive root");
var views=new FolderViewSettingsStore(Path.Combine(root,"views.json"));
await views.SaveAsync(@"C:\data", new FolderViewSettings(3));
FolderViewSettingsStore.Remember=false;
Check((await views.LoadAsync(@"C:\data")).ViewMode==0,"Ignore saved views");
await views.SaveAsync(@"C:\data",new FolderViewSettings(2));
FolderViewSettingsStore.Remember=true;
Check((await views.LoadAsync(@"C:\data")).ViewMode==3,"Preserve saved views while disabled");
var history=new VisitHistory(Path.Combine(root,"history.json"));
await history.RecordAsync(@"C:\keep");
await history.ClearAsync();
var reload=new VisitHistory(Path.Combine(root,"history.json")); await reload.LoadAsync();
Check(reload.Visits.Count==0,"Clear persisted");
DirTrail.Models.FileItem.ShowExtensions=false;
var file=new DirTrail.Models.FileItem {Name="report.xlsx"};
Check(file.DisplayName=="report" && file.Name=="report.xlsx","Display does not change real name");
Check(new DirTrail.Models.FileItem {Name="folder.ext",IsDirectory=true}.DisplayName=="folder.ext","Folder name");
Check(new DirTrail.Models.FileItem {Name=".gitignore"}.DisplayName==".gitignore","Dotfile");
Console.WriteLine("PASS: settings roundtrip, history exclusion boundaries, clear, folder-view opt-out, extension display");
}
}
}
"@
Add-Type -TypeDefinition ("#nullable enable`n" + $source + $checks)
$root = Join-Path ($env:DIRTRAIL_TEST_FIXTURE_ROOT ?? (Join-Path $env:USERPROFILE 'Downloads')) ('DirTrail-SettingsTest-' + [guid]::NewGuid().ToString('N'))
[DirTrail.Services.SettingsManagementChecks]::Run($root).GetAwaiter().GetResult()
"Harness retained at $root"
