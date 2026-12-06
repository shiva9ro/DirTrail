using System;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml.Data;

namespace DirTrail.Views;

internal sealed class ItemAutomationIdConverter(Func<object?, string> getId) : IValueConverter
{
    internal static string ForPath(string prefix, string? path) =>
        string.IsNullOrEmpty(path) ? "" : $"{prefix}.{System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))}";

    public object Convert(object value, Type targetType, object parameter, string language) => getId(value);

    public object ConvertBack(object value, Type targetType, object parameter, string language) =>
        throw new NotSupportedException();
}
