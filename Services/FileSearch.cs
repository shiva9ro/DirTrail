using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DirTrail.Services;

internal sealed record SearchResult(string Path, bool IsDirectory)
{
    public DirTrail.Models.FileItem Item { get; init; } = new();
    public string SizeText => IsDirectory ? "" : Item.SizeText;
    public string MatchText => NameMatched && ContentMatched ? "名前・内容" : ContentMatched ? "内容" : "名前";
    public bool NameMatched { get; init; }
    public bool ContentMatched { get; init; }
}
internal sealed record SearchReport(IReadOnlyList<SearchResult> Results, bool Limited, int SkippedDirectories, string Warning = "", int ScannedFiles = 0, int FailedFiles = 0)
{
    public string[] MissingTools { get; init; } = Array.Empty<string>();
    public int FilesFound { get; init; }
    public int TextCandidates { get; init; }
    public int DocumentCandidates { get; init; }
    public int ExcludedContentFiles { get; init; }
    public int UnsupportedContentFiles { get; init; }
}

internal static partial class FileSearch
{
    public const int Limit = 1000;

    public static System.Text.RegularExpressions.Regex CreatePattern(string query, bool ignoreCase) =>
        SearchProcess.CreatePattern(query, ignoreCase);

    public static HashSet<string> ParseExtensions(string value)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string part in value.Split(new[] { ';', ',', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string ext = part.StartsWith("*.") ? part.Substring(1) : part.StartsWith('.') ? part : "." + part;
            if (ext.Length < 2 || ext.Substring(1).Any(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-'))
                throw new ArgumentException("拡張子は pdf;docx;xlsx のように指定してください。");
            result.Add(ext);
        }
        return result;
    }

    public static async Task ExportCsvAsync(string path, IReadOnlyList<SearchResult> rows, string root, string query, string conditions, string outcome, string? csvHeader = null, Func<SearchResult, string>? matchLabel = null)
    {
        static string Cell(string value)
        {
            // Spreadsheet applications must treat file names and queries as text.
            if (value.TrimStart().Length > 0 && "=+-@".Contains(value.TrimStart()[0])) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }
        await using var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(true));
        await writer.WriteLineAsync(csvHeader ?? "名前,フルパス,種類,サイズ（バイト）,更新日時,一致対象,検索範囲,検索文字列,検索条件,検索状態");
        foreach (var row in rows)
            await writer.WriteLineAsync(string.Join(",", new[] { row.Item.Name, row.Path, row.Item.Type,
                row.IsDirectory ? "" : row.Item.Size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                row.Item.Modified.ToString("O"), matchLabel?.Invoke(row) ?? row.MatchText, root, query, conditions, outcome }.Select(Cell)));
        if (rows.Count == 0)
            await writer.WriteLineAsync(string.Join(",", new[] { "", "", "", "", "", "", root, query, conditions, outcome }.Select(Cell)));
    }

    public static bool MatchesLocation(string path, string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .All(word => Fuzzy(path, word));
    private static bool Fuzzy(string text, string query)
    {
        int index = 0;
        foreach (char c in text)
            if (index < query.Length && char.ToUpperInvariant(c) == char.ToUpperInvariant(query[index])) index++;
        return index == query.Length;
    }

    public static string? FindRipgrep()
    {
        return SearchTools.Resolve("rg", "");
    }

    public static bool IsNetworkLocation(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try { return new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network; }
        catch { return false; }
    }

    public static Task<SearchReport> SearchAsync(string executable, string root, string query,
        bool contents, bool recursive, CancellationToken token) => SearchAsync(root, query,
            new SearchOptions { Mode = contents ? SearchMode.Both : SearchMode.Names, Recursive = recursive, Ripgrep = executable }, null, token);
    public static Task<SearchReport> NamesAsync(string root, string query, CancellationToken token, bool recursive = true) =>
        SearchAsync(root, query, new SearchOptions { Recursive = recursive }, null, token);
    public static Task<SearchReport> ContentsAsync(string executable, string root, string query, CancellationToken token, bool recursive = true) =>
        SearchAsync(root, query, new SearchOptions { Mode = SearchMode.Contents, Recursive = recursive, Ripgrep = executable }, null, token);
}
