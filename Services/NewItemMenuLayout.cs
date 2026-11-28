using System;
using System.Linq;

namespace DirTrail.Services;

internal static class NewItemMenuLayout
{
    internal static readonly (string Id, string Label, string Extension, string NameKey)[] Items =
    {
        ("folder", "NewFolderShortcut", "", "NewFolderName"),
        ("shortcut", "NewShellShortcut", ".lnk", "NewShortcutName"),
        ("text", "TextDocument", ".txt", "NewTextName"),
        ("excel", "ExcelWorkbook", ".xlsx", "NewExcelName"),
        ("word", "WordDocument", ".docx", "NewWordName"),
        ("powerpoint", "PowerPointPresentation", ".pptx", "NewPowerPointName")
    };

    internal static string[] Parse(string? order)
    {
        var defaults = Items.Select(item => item.Id).ToArray();
        return (order ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Where(id => defaults.Contains(id, StringComparer.Ordinal))
            .Concat(defaults)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }
}
