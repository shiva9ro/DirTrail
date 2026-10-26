using System;
using System.Collections.Generic;
using System.Linq;

namespace DirTrail.Services;

internal static class ContextMenuLayout
{
    public const string DefaultOrder = "open,tab,properties,copy,cut,paste,rename,delete,path,names,other-copy,other-move,folder-path,new";
    public static readonly (string Id, string Label)[] Commands =
    {
        ("open", "開く (Enter)"), ("tab", "新しいタブで開く"), ("properties", "プロパティ (Alt+Enter)"),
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
}
