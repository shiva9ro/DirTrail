using System;
using Microsoft.UI.Xaml.Data;
using DirTrail.Services;

namespace DirTrail.Localization;

public sealed class SearchMatchConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) =>
        value is SearchResult result ? UiText.SearchMatchLabel(result) : "";
    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
