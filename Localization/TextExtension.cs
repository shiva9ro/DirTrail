using DirTrail.Services;
using Microsoft.UI.Xaml.Markup;

namespace DirTrail.Localization;

[MarkupExtensionReturnType(ReturnType = typeof(string))]
public sealed class TextExtension : MarkupExtension
{
    public string Key { get; set; } = "";
    protected override object ProvideValue() => UiText.Get(Key);
}
