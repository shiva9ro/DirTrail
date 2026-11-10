using System;
using Microsoft.UI.Xaml.Data;
using DirTrail.Models;
using DirTrail.Services;

namespace DirTrail.Localization;

public sealed class ItemDescriptionConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        if (value is HistoryBranch branch)
            return branch.Path + "\n" + (branch.Visit is null ? UiText.Get("HistoryParent")
                : branch.Visit.Count == 0 ? UiText.Get("HistoryZoxide")
                : UiText.Format("HistoryVisited", branch.Visit.LastVisited.ToLocalTime(), branch.Visit.Count));
        if (value is not FileItem item) return "";
        if (parameter as string == "Size")
            return item.IsFolderSizePartial ? item.SizeText.Replace("（一部）", UiText.Get("SizePartial")) : item.SizeText;
        if (!item.IsDirectory) return item.SizeText;
        if (item.IsFolderSizeBusy) return UiText.Get("SizeCalculatingTip");
        return item.FolderSizeMeasuredAt is { } time
            ? UiText.Format("SizeMeasuredTip", time) + (item.IsFolderSizePartial ? UiText.Get("SizePartialTip") : "")
            : UiText.Get("SizeCalculateTip");
    }
    public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
}
