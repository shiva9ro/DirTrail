using System;
using System.Collections.Generic;
using System.Linq;

namespace DirTrail.Services;

internal static class ContextMenuLayout
{
    public const string OpenWithLabel = "プログラムから開く…";
    public const string DefaultOrder = "open,open-with,tab,properties,copy,cut,paste,rename,delete,path,names,other-copy,other-move,folder-path,new";
    public static readonly (string Id, string Label)[] Commands =
    {
        ("open", "開く (Enter)"), ("open-with", OpenWithLabel), ("tab", "新しいタブで開く"), ("properties", "プロパティ (Alt+Enter)"),
        ("copy", "コピー (Ctrl+C)"), ("cut", "切り取り (Ctrl+X)"), ("paste", "この場所に貼り付け (Ctrl+V)"),
        ("rename", "名前の変更 (F2)"), ("delete", "削除 (Delete)"), ("path", "パスのコピー (Ctrl+Shift+C)"),
        ("names", "ファイル名のコピー"), ("other-copy", "反対のペインへコピー"), ("other-move", "反対のペインへ移動"),
        ("folder-path", "現在のフォルダーのパスをコピー"), ("new", "新規作成")
    };
    public static readonly string[] PrimaryCommands = { "cut", "copy", "paste", "rename", "delete", "properties" };
    public static bool IsPrimary(string? id) => id is not null && PrimaryCommands.Contains(id);
    public static string[] Parse(string? value)
    {
        var known = Commands.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        return (value ?? DefaultOrder).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(known.Contains).Distinct(StringComparer.Ordinal).ToArray();
    }
    public static string? IdForLabel(string label) => Commands.FirstOrDefault(x => x.Label == label).Id;

    internal static bool CanPinLegacyCommand(string verb) => !string.IsNullOrWhiteSpace(verb) &&
        !verb.StartsWith("session-command:", StringComparison.OrdinalIgnoreCase) &&
        verb.ToLowerInvariant() is not ("open" or "cut" or "copy" or "paste" or "rename" or "delete" or "properties" or "copyaspath");

    internal static bool IsSidebarExtension(string verb) => !string.IsNullOrWhiteSpace(verb) &&
        verb.ToLowerInvariant() is not ("open" or "opennew" or "opennewwindow" or "opennewtab" or
        "cut" or "copy" or "paste" or "pastelink" or "rename" or "delete" or "properties" or "copyaspath" or
        "link" or "pintohome" or "unpinfromhome" or "pintostartscreen" or "eject" or "format");

    // Known verbs can supply a label that is independent of the current selection.
    internal static string? LegacyPinLabelKey(string verb) => verb.ToLowerInvariant() switch
    {
        "sevenzipcompress" => "LegacyPin7ZipCompress",
        "sevenzipcompresstozip" => "LegacyPin7ZipToZip",
        "sevenzipcompressto7z" => "LegacyPin7ZipTo7z",
        "sevenzipcompressemail" => "LegacyPin7ZipCompressEmail",
        "sevenzipcompresstozipemail" => "LegacyPin7ZipToZipEmail",
        "sevenzipcompressto7zemail" => "LegacyPin7ZipTo7zEmail",
        "sevenzipextract" => "LegacyPin7ZipExtract",
        "sevenzipextracthere" => "LegacyPin7ZipExtractHere",
        "sevenzipextractto" => "LegacyPin7ZipExtractTo",
        "sevenzipopen" => "LegacyPin7ZipOpen",
        "sevenziptest" => "LegacyPin7ZipTest",
        "sevenzip.open.*" => "LegacyPin7ZipOpenChoose",
        "sevenzip.open.#" => "LegacyPin7ZipOpenHash",
        "sevenzip.open.#:e" => "LegacyPin7ZipOpenHashE",
        "sevenzip.open.7z" => "LegacyPin7ZipOpen7Z",
        "sevenzip.open.cab" => "LegacyPin7ZipOpenCAB",
        "sevenzip.open.rar" => "LegacyPin7ZipOpenRAR",
        "sevenzip.open.zip" => "LegacyPin7ZipOpenZIP",
        "sevenzip.checksum.calc.*" => "LegacyPin7ZipChecksumAll",
        "sevenzip.checksum.generate.sha256" => "LegacyPin7ZipChecksumGenerate",
        "sevenzip.checksum.test.hash" => "LegacyPin7ZipChecksumTest",
        "sevenzip.checksum.calc.crc32" => "LegacyPin7ZipChecksumCRC32",
        "sevenzip.checksum.calc.crc64" => "LegacyPin7ZipChecksumCRC64",
        "sevenzip.checksum.calc.xxh64" => "LegacyPin7ZipChecksumXXH64",
        "sevenzip.checksum.calc.md5" => "LegacyPin7ZipChecksumMD5",
        "sevenzip.checksum.calc.sha1" => "LegacyPin7ZipChecksumSHA1",
        "sevenzip.checksum.calc.sha256" => "LegacyPin7ZipChecksumSHA256",
        "sevenzip.checksum.calc.sha384" => "LegacyPin7ZipChecksumSHA384",
        "sevenzip.checksum.calc.sha512" => "LegacyPin7ZipChecksumSHA512",
        "sevenzip.checksum.calc.sha3-256" => "LegacyPin7ZipChecksumSHA3256",
        "sevenzip.checksum.calc.blake2sp" => "LegacyPin7ZipChecksumBLAKE2sp",
        "openfilelocation" or "opencontaining" => "LegacyPinOpenLocation",
        "openas" => "LegacyPinOpenAs",
        _ => null
    };
}
