using System;
using System.IO;
using System.ComponentModel;

namespace DirTrail.Models;

public class FileItem : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    // Called on the UI thread. Keep the row identity and only notify changed display values.
    public bool UpdateFrom(FileItem value)
    {
        bool previewChanged = Name != value.Name || Size != value.Size || Modified != value.Modified ||
            Attributes != value.Attributes || WpdObject != value.WpdObject;
        string sizeText = SizeText, modifiedText = ModifiedText, createdText = CreatedText, attributesText = AttributesText;
        bool renamed = Name != value.Name;
        bool pathChanged = FullPath != value.FullPath;
        Name = value.Name; FullPath = value.FullPath;
        if (pathChanged) Notify(nameof(FullPath));
        Size = value.Size; Modified = value.Modified; Created = value.Created; Attributes = value.Attributes;
        WpdObject = value.WpdObject;
        if (renamed) { Notify(nameof(Name)); Notify(nameof(DisplayName)); Notify(nameof(Type)); Notify(nameof(Extension)); }
        if (sizeText != SizeText) { Notify(nameof(SizeText)); Notify(nameof(FolderSizeState)); }
        if (modifiedText != ModifiedText) Notify(nameof(ModifiedText));
        if (createdText != CreatedText) Notify(nameof(CreatedText));
        if (attributesText != AttributesText) Notify(nameof(AttributesText));
        return previewChanged;
    }

    private bool _isCut;
    public double CutOpacity => _isCut ? 0.4 : 1.0;
    internal void SetCut(bool value)
    {
        if (_isCut == value) return;
        _isCut = value;
        Notify(nameof(CutOpacity));
    }

    public string CreatedText => Created == default ? string.Empty : Created.ToString("yyyy/MM/dd HH:mm");
    internal sealed record RecycleData(string Name, string OriginalLocation, DateTime? DeletedDate, byte[] ItemId,
        string RecyclePath, string Type, long? Size, bool IsFolder, DateTime Created, DateTime Modified);
    internal RecycleData? RecycleEntry { get; init; }
    public string OriginalLocation => RecycleEntry?.OriginalLocation ?? "";
    public DateTime Deleted => RecycleEntry?.DeletedDate ?? default;
    public string DeletedText => RecycleEntry?.DeletedDate?.ToString("yyyy/MM/dd HH:mm") ?? "";
    public string Extension => IsDirectory ? string.Empty : Path.GetExtension(Name);
    public string AttributesText => string.Concat(
        Attributes.HasFlag(FileAttributes.ReadOnly) ? "R" : "",
        Attributes.HasFlag(FileAttributes.Hidden) ? "H" : "",
        Attributes.HasFlag(FileAttributes.System) ? "S" : "",
        Attributes.HasFlag(FileAttributes.Archive) ? "A" : "",
        Attributes.HasFlag(FileAttributes.Compressed) ? "C" : "",
        Attributes.HasFlag(FileAttributes.Encrypted) ? "E" : "",
        Attributes.HasFlag(FileAttributes.ReparsePoint) ? "L" : "",
        Attributes.HasFlag(FileAttributes.Offline) ? "O" : "");

    internal static bool ShowExtensions { get; set; } = true;
    public string DisplayName => ShowExtensions || IsDirectory || Name.StartsWith('.') && Name.IndexOf('.', 1) < 0 ? Name : Path.GetFileNameWithoutExtension(Name);
    internal void RefreshDisplayName() => Notify(nameof(DisplayName));
    public bool IsPortable => FullPath.StartsWith("portable://", StringComparison.OrdinalIgnoreCase);
    internal sealed record PortableObject(string DeviceId, long SessionId, string ObjectId);
    internal PortableObject? WpdObject { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FullPath { get; set; } = string.Empty;
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public DateTime Modified { get; set; }
    public DateTime Created { get; set; }
    public FileAttributes Attributes { get; set; }
    public string IconGlyph => Name == ".." ? "\uE74A" : IsDirectory ? "\uE8B7" : Path.GetExtension(Name).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".webp" or ".tif" or ".tiff" or ".heic" => "\uEB9F",
        ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" => "\uE714",
        ".mp3" or ".wav" or ".flac" or ".m4a" or ".ogg" => "\uE8D6",
        ".zip" or ".7z" or ".rar" or ".gz" or ".tar" => "\uF012",
        ".pdf" => "\uEA90",
        ".xls" or ".xlsx" or ".csv" or ".ods" => "\uE9F9",
        ".doc" or ".docx" or ".txt" or ".rtf" or ".md" => "\uE8A5",
        ".ppt" or ".pptx" or ".odp" => "\uE8F9",
        ".cs" or ".py" or ".js" or ".ts" or ".json" or ".html" or ".xml" or ".rs" => "\uE943",
        ".exe" or ".msi" => "\uECAA",
        ".lnk" or ".url" => "\uE71B",
        _ => "\uE7C3"
    };
    public string ModifiedText => Modified == default ? string.Empty : Modified.ToString("yyyy/MM/dd HH:mm");
    // RGB only: the model stays independent of XAML and performs no file I/O.
    public uint IconRgb => Name == ".." ? 0x78B8FFu : IsDirectory ? 0xF4C45Eu : IconGlyph switch
    {
        "\uEB9F" => 0xB79AFFu, // images
        "\uE714" => 0xEF91C3u, // video
        "\uE8D6" => 0xEFA76Fu, // audio
        "\uF012" => 0xD5A3FFu, // archives
        "\uEA90" => 0xFF8585u, // PDF
        "\uE9F9" => 0x72D5A0u, // spreadsheets
        "\uE8A5" => 0x80B7FFu, // documents
        "\uE8F9" => 0xFFAC7Fu, // presentations
        "\uE943" => 0x65D5D0u, // source code
        "\uECAA" => 0x87A7FFu, // applications
        "\uE71B" => 0x69CCE6u, // shortcuts
        _ => 0xA8BCD4u
    };

    public string Type => RecycleEntry?.Type ?? (IsDirectory ? "Folder" : (Path.GetExtension(Name) is string ext && ext.Length > 0 ? ext.ToUpperInvariant() : "File"));

    public long? FolderBytes { get; private set; }
    private bool _sizeBusy, _sizePartial;
    private DateTime? _sizeMeasuredAt;
    public bool IsFolderSizeBusy => _sizeBusy;
    public bool IsFolderSizePartial => _sizePartial;
    public DateTime? FolderSizeMeasuredAt => _sizeMeasuredAt;
    public FileItem FolderSizeState => this;
    public string FolderSizeDescription => !IsDirectory ? SizeText : _sizeBusy ? "フォルダー容量を取得しています"
        : _sizeMeasuredAt is { } time ? $"{time:yyyy/MM/dd HH:mm:ss} 時点の容量。クリックで再取得" + (_sizePartial ? "（未取得・リンク除外あり）" : "")
        : "クリックしてフォルダー容量を取得";
    public void SetFolderSize(long? bytes, bool partial = false, DateTime? measuredAt = null, bool busy = false)
    {
        FolderBytes = bytes; _sizePartial = partial; _sizeMeasuredAt = measuredAt; _sizeBusy = busy;
        Notify(nameof(SizeText)); Notify(nameof(FolderSizeDescription)); Notify(nameof(FolderSizeState));
    }
    public string SizeText => RecycleEntry is { } recycled ? (recycled.Size is long size ? FormatSize(size) : "") :
        IsPortable && (IsDirectory || Size < 0) ? "" : !IsDirectory ? FormatSize(Size) : _sizeBusy ? "Calculating..."
        : FolderBytes is { } bytes ? FormatSize(bytes) + (_sizePartial ? "（一部）" : "") : "View size";

    private static readonly string[] SizeUnits = { "B", "KB", "MB", "GB", "TB" };
    internal static string FormatSize(long size)
    {
        if (size < 1024) return $"{size} B";
        double value = size;
        int unit = 0;
        while (value >= 1024 && unit < SizeUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:N1} {SizeUnits[unit]}";
    }
}
