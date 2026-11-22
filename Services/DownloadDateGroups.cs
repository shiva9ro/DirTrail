using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace DirTrail.Services;

internal static class DownloadDateGroups
{
    private static readonly Lazy<string> Downloads = new(() =>
    {
        var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        IntPtr pointer = IntPtr.Zero;
        try
        {
            if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out pointer) == 0)
                return Marshal.PtrToStringUni(pointer) ?? "";
        }
        finally { if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    });

    internal static string DownloadsPath => Downloads.Value;

    public static bool IsDownloads(string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(Downloads.Value), StringComparison.OrdinalIgnoreCase);

    public static int Bucket(DateTime value, DateTime today)
    {
        if (value == default) return 9999;
        var date = value.Date;
        if (date > today) return 0;
        if (date == today) return 1;
        if (date == today.AddDays(-1)) return 2;
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var week = today.AddDays(-((7 + (int)today.DayOfWeek - (int)firstDay) % 7));
        if (date >= week) return 3;
        if (date >= week.AddDays(-7)) return 4;
        var month = new DateTime(today.Year, today.Month, 1);
        if (date >= month) return 5;
        if (date >= month.AddMonths(-1)) return 6;
        if (date.Year == today.Year) return 7;
        if (date.Year == today.Year - 1) return 8;
        return 10000 - date.Year;
    }

    public static string Title(int bucket) => bucket switch
    {
        0 => "未来の日付", 1 => "今日", 2 => "昨日", 3 => "今週",
        4 => "先週", 5 => "今月", 6 => "先月", 7 => "今年", 8 => "昨年",
        9999 => "日時不明", _ => $"{10000 - bucket}年"
    };

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
}
