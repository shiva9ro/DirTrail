using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using DirTrail.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace DirTrail;

public sealed partial class MainWindow
{
    private static readonly SemaphoreSlim OperationMetadataSlots = new(4);

    internal static ContentDialog BuildOperationDialog(OperationPrompt prompt,
        XamlRoot root, CancellationToken token)
    {
        bool permanent = prompt.Action is "PermanentDelete" or "EmptyRecycleBin";
        bool rename = prompt.Message is "RenameExtensionPrompt" or "MultiRenameExtensionPrompt";
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Format(prompt.Message, prompt.Paths.Length) +
                (prompt.Message == "DeleteItemsConfirm" && permanent ? "\n" + UiText.Get("PortableDeleteHelp") : ""),
            TextWrapping = TextWrapping.Wrap
        });

        var entries = prompt.Items ?? prompt.Paths.Select(path => new OperationPromptItem(path)).ToArray();
        if (entries.Length > 0)
        {
            var rows = new StackPanel { Spacing = 1 };
            foreach (var entry in entries)
            {
                var row = new StackPanel { Spacing = 10, Padding = new Thickness(12) };
                if (entry.OtherPath is null)
                    row.Children.Add(BuildOperationEntry(entry.Path, entry.DisplayName, entry.Location,
                        entry.IsFolder, null, showMetadata: false, root, token));
                if (entry.OtherPath is { } other)
                {
                    var comparison = new Grid { ColumnSpacing = 12 };
                    comparison.ColumnDefinitions.Add(new ColumnDefinition());
                    comparison.ColumnDefinitions.Add(new ColumnDefinition());
                    comparison.Children.Add(BuildOperationEntry(entry.Path, null, null, entry.IsFolder,
                        rename ? "OperationBeforeRename" : "OperationIncomingFile", !rename, root, token));
                    var destination = BuildOperationEntry(other, null, null, rename ? false : null,
                        rename ? "OperationAfterRename" : "OperationExistingFile", !rename, root, token);
                    Grid.SetColumn(destination, 1);
                    comparison.Children.Add(destination);
                    row.Children.Add(comparison);
                }
                rows.Children.Add(new Border
                {
                    Background = OperationBrush("CardBackgroundFillColorDefaultBrush"),
                    BorderBrush = OperationBrush("CardStrokeColorDefaultBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Child = row
                });
            }
            content.Children.Add(new ScrollViewer
            {
                MaxHeight = Math.Max(100, Math.Min(320, root.Size.Height - 250)),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = rows
            });
        }

        return new ContentDialog
        {
            XamlRoot = root,
            Title = UiText.Get(permanent ? "OperationPermanentDeleteTitle" : rename ? "OperationExtensionTitle"
                : prompt.CanSkip ? "OperationConflictTitle" : prompt.Action),
            Content = content,
            MinWidth = Math.Min(prompt.CanSkip || rename ? 500 : 420, Math.Max(0, root.Size.Width - 48)),
            PrimaryButtonText = prompt.CanProceed ? UiText.Get(prompt.Action) : "",
            PrimaryButtonStyle = permanent ? new Style(typeof(Button))
            {
                Setters =
                {
                    new Setter(Control.BackgroundProperty, OperationBrush("SystemFillColorCriticalBrush")),
                    new Setter(Control.ForegroundProperty, OperationBrush("TextOnAccentFillColorPrimaryBrush"))
                }
            } : null,
            SecondaryButtonText = prompt.CanSkip ? UiText.Get("OperationSkip") : "",
            CloseButtonText = UiText.Get("Cancel"),
            DefaultButton = !prompt.CanProceed || prompt.CanSkip || prompt.Message == "MultiRenameExtensionPrompt" ||
                prompt.Action is "EmptyRecycleBin" or "Open" or "OperationRetry"
                ? ContentDialogButton.Close : ContentDialogButton.Primary
        };
    }

    private static FrameworkElement BuildOperationEntry(string path, string? displayName, string? location,
        bool? folder, string? label, bool showMetadata, XamlRoot root, CancellationToken token)
    {
        string name = displayName ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        var labels = new StackPanel { Spacing = 3 };
        if (label is not null)
            labels.Children.Add(new TextBlock { Text = UiText.Get(label), FontSize = 12 });
        var line = new Grid { ColumnSpacing = 10 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new Grid { VerticalAlignment = VerticalAlignment.Center };
        var glyph = new FontIcon { Glyph = folder == true ? "\uE8B7" : "\uE8A5", FontSize = 22 };
        var image = new Image { Width = 32, Height = 32 };
        icon.Children.Add(glyph);
        icon.Children.Add(image);
        line.Children.Add(icon);
        var details = new StackPanel { Spacing = 2 };
        details.Children.Add(new TextBlock
        {
            Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        var secondary = new TextBlock
        {
            Text = location ?? Path.GetDirectoryName(path) ?? "",
            FontSize = 12, Foreground = OperationBrush("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTipService.SetToolTip(secondary, secondary.Text);
        details.Children.Add(secondary);
        var metadata = new TextBlock { FontSize = 12, Foreground = secondary.Foreground, TextWrapping = TextWrapping.Wrap };
        if (showMetadata) details.Children.Add(metadata);
        Grid.SetColumn(details, 1);
        line.Children.Add(details);
        labels.Children.Add(line);
        line.Loaded += LoadDetails;
        return labels;

        async void LoadDetails(object sender, RoutedEventArgs args)
        {
            line.Loaded -= LoadDetails;
            try
            {
                var file = (Folder: folder.GetValueOrDefault(), Size: (long?)null, Modified: default(DateTime));
                if (folder is null || showMetadata)
                {
                    await OperationMetadataSlots.WaitAsync(token);
                    try
                    {
                        file = await Task.Run(() =>
                        {
                            var info = new FileInfo(path);
                            bool directory = File.GetAttributes(path).HasFlag(FileAttributes.Directory);
                            return (directory, directory ? (long?)null : info.Length, info.LastWriteTime);
                        }, token);
                    }
                    finally { OperationMetadataSlots.Release(); }
                }
                if (token.IsCancellationRequested) return;
                glyph.Glyph = file.Folder ? "\uE8B7" : "\uE8A5";
                if (showMetadata)
                    metadata.Text = file.Size is long bytes
                        ? $"{FileItem.FormatSize(bytes)} · {file.Modified:g}"
                        : $"{UiText.Get("Folder")} · {file.Modified:g}";
                var png = await ShellIconService.GetTypeAsync(Path.GetExtension(name), file.Folder,
                    ShellIconService.PixelSize(32, root.RasterizationScale), token);
                if (png is null || token.IsCancellationRequested) return;
                var source = await PreviewImages.GetAsync(png);
                if (source is null || token.IsCancellationRequested) return;
                image.Source = source;
                glyph.Visibility = Visibility.Collapsed;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException) { }
        }
    }

    private static Brush OperationBrush(string key) => (Brush)Application.Current.Resources[key];
}
