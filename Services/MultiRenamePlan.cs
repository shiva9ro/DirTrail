using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace DirTrail.Services;

internal sealed record RenameSource(string Path, bool Directory);
internal sealed record RenameChange(string Source, string Name, string Destination)
{
    public bool Changed => !string.Equals(System.IO.Path.GetFileName(Source), Name, StringComparison.Ordinal);
}
internal static class MultiRenamePlan
{
    internal static RenameChange[] Create(RenameSource[] sources, string find, string replacement, bool regex, bool caseSensitive, DateTime date)
    {
        if (find.Length == 0) return sources.Select(s => new RenameChange(s.Path, Path.GetFileName(s.Path), s.Path)).ToArray();
        var pattern = new Regex(regex ? find : Regex.Escape(find),
            caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        if (sources.Any(parent => parent.Directory && sources.Any(child => !ReferenceEquals(parent, child) &&
            child.Path.StartsWith(parent.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))))
            throw new ArgumentException("親フォルダーとその配下の項目は同時に変更できません。");
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var result = sources.Select((source, index) =>
        {
            if (elapsed.ElapsedMilliseconds > 1500) throw new ArgumentException("条件や対象数を減らしてください。");
            string name = Path.GetFileName(source.Path);
            string ext = source.Directory || name.LastIndexOf('.') <= 0 ? "" : Path.GetExtension(name);
            string stem = ext.Length == 0 ? name : name[..^ext.Length];
            string value = replacement.Replace("[FILENAME]", stem).Replace("[EXT]", ext)
                .Replace("[N]", (index + 1).ToString()).Replace("[INDEX]", index.ToString())
                .Replace("[DATE]", date.ToString("yyyy-MM-dd"));
            // Match evaluator keeps literal '$' in replacement names; token syntax follows Waydir.
            string renamed = pattern.Replace(name, _ => value);
            ShellCopyService.ValidateName(renamed);
            if (renamed.Length > 255) throw new ArgumentException("名前は255文字以内にしてください。");
            return new RenameChange(source.Path, renamed, Path.Combine(Path.GetDirectoryName(source.Path)!, renamed));
        }).ToArray();
        if (result.Select(x => x.Destination).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Length)
            throw new ArgumentException("変更後の名前が重複しています。");
        var originals = sources.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (result.Any(x => x.Changed && !string.Equals(x.Source, x.Destination, StringComparison.OrdinalIgnoreCase) && originals.Contains(x.Destination)))
            throw new ArgumentException("別の選択項目と名前が衝突します。名前の入れ替えはできません。");
        return result;
    }
}
