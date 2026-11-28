using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private sealed record AddressPart(string Label, string Path)
    {
        public override string ToString() => Label;
    }
    private void UpdateAddressCrumbs()
    {
        var parts = new List<AddressPart>();
        if (IsRecycleBinOpen)
        {
            AddressCrumbs.ItemsSource = new[] { new AddressPart(Services.UiText.Get("RecycleBin"), "") };
            PathBox.Visibility = Visibility.Collapsed;
            AddressCrumbs.Visibility = Visibility.Visible;
            return;
        }
        string path = SessionPath;
        if (Services.PortableLocation.IsPortable(path))
        {
            var locations = new Stack<string>();
            for (string? current = path; current is not null; current = Services.PortableLocation.Parent(current)) locations.Push(current);
            foreach (string current in locations) parts.Add(new AddressPart(Services.PortableDeviceService.DisplayName(current), current));
        }
        else if (path.StartsWith(@"\\"))
        {
            string current = @"\";
            foreach (var part in path.Substring(2).Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                current += "\\" + part;
                parts.Add(new AddressPart(parts.Count == 0 ? @"\\" + part : part, current));
            }
        }
        else if (Path.GetPathRoot(path) is { Length: > 0 } root)
        {
            parts.Add(new AddressPart(root, root));
            string current = root;
            foreach (var part in path.Substring(root.Length).Split('\\', StringSplitOptions.RemoveEmptyEntries))
            { current = Path.Combine(current, part); parts.Add(new AddressPart(part, current)); }
        }
        AddressCrumbs.ItemsSource = parts;
        PathBox.Text = Services.PortableDeviceService.DisplayAddress(path);
        PathBox.Visibility = Visibility.Collapsed;
        AddressCrumbs.Visibility = Visibility.Visible;
    }
    private void AddressCrumb_Click(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is AddressPart { Path.Length: > 0 } part && !string.Equals(part.Path, _currentPath, StringComparison.OrdinalIgnoreCase))
            NavigateTo(part.Path);
    }
    private void EditAddress_Click(object sender, RoutedEventArgs e) => FocusAddress();
    private void AddressArea_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // Breadcrumb items retain their single-click navigation; only blank space edits.
        if (!ReferenceEquals(e.OriginalSource, sender)) return;
        FocusAddress();
        e.Handled = true;
    }
    private void AddressArea_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        FocusAddress();
        e.Handled = true;
    }
    private void ToggleFilter_Click(object sender, RoutedEventArgs e)
    {
        if (FilterBox.Visibility == Visibility.Visible)
        { FilterBox.Text = ""; FilterBox.Visibility = Visibility.Collapsed; FocusFileList(); }
        else FocusFilter();
    }
    private void Filter_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape) return;
        FilterBox.Text = ""; FilterBox.Visibility = Visibility.Collapsed; FocusFileList(); e.Handled = true;
    }
}
