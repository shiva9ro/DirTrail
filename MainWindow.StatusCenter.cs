using System;
using System.Collections.Generic;
using System.Linq;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DirTrail;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly StackPanel _statusRows = new() { Spacing = 10 };
    private readonly Dictionary<Guid, (Border Root, TextBlock Title, TextBlock Detail, ProgressBar Progress, TextBlock Summary, FontIcon Icon, TextBlock State, Button Dismiss, Border IconBackground)> _statusCards = new();
    private OperationSnapshot[] _lastOperations = Array.Empty<OperationSnapshot>();
    private bool _statusOpen;
    private Button? _statusClear;
    private ScrollViewer? _statusScroll;
    private void InitializeStatusCenter()
    {
        _statusTimer.Tick += (_, _) => RefreshStatusCenter();
        _statusTimer.Start();
        Closed += (_, _) => _statusTimer.Stop();
        RefreshStatusCenter();
    }
    private void StatusCenter_Click(object sender, RoutedEventArgs args)
    {
        var flyout = new Flyout();
        var content = new StackPanel { Spacing = 12, Width = Math.Max(180, Math.Min(440, WindowRoot.XamlRoot.Size.Width - 64)) };
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = UiText.Get("Operations"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(header);
        // A new flyout must not attach a panel still parented to a previous ScrollViewer.
        if (_statusScroll is not null) _statusScroll.Content = null;
        _statusScroll = new ScrollViewer { Content = _statusRows, MaxHeight = Math.Max(100, Math.Min(420, WindowRoot.XamlRoot.Size.Height - 180)),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        content.Children.Add(_statusScroll);
        var clear = new Button { Content = UiText.Get("ClearCompleted"), FontSize = 12, Padding = new Thickness(8, 4, 8, 4) };
        _statusClear = clear;
        clear.Click += (_, _) => { OperationCenter.ClearCompleted(); RefreshStatusCenter(force: true); };
        Grid.SetColumn(clear, 1); header.Children.Add(clear);
        flyout.Content = content;
        flyout.Closed += (_, _) => _statusOpen = false;
        _statusOpen = true;
        RefreshStatusCenter(force: true);
        flyout.ShowAt(StatusCenterButton);
    }
    private void RefreshStatusCenter(bool force = false)
    {
        if (_statusOpen) OperationCenter.AcknowledgeCompleted();
        var items = OperationCenter.Snapshot();
        if (!force && items.SequenceEqual(_lastOperations)) return;
        _lastOperations = items;
        int running = items.Count(item => item.Active);
        var unread = items.Where(item => !item.Active && !item.Acknowledged).ToArray();
        // Files keeps failures visible until their cards are removed, even after opening the center.
        int errors = items.Count(item => !item.Active && item.State is "失敗" or "一部失敗");
        int canceled = items.Count(item => item.State == "中断");
        bool hasResult = unread.Length > 0 || errors > 0 || canceled > 0;
        string resultColor = errors > 0 ? "SystemFillColorCriticalBrush" : canceled > 0 ? "SystemFillColorSolidNeutralBrush" : "SystemFillColorSuccessBrush";
        var active = items.Where(item => item.Active).ToArray();
        StatusCenterRing.IsActive = running > 0;
        StatusCenterRing.IsIndeterminate = active.Any(item => item.Percent is null);
        StatusCenterRing.Value = running > 0 ? active.Average(item => item.Percent ?? 0) : 0;
        StatusCenterRing.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorAttentionBrush"];
        StatusCenterRing.Visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusCenterResultCircle.Visibility = running == 0 && hasResult ? Visibility.Visible : Visibility.Collapsed;
        StatusCenterResultCircle.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[resultColor];
        StatusCenterIcon.Visibility = running > 0 ? Visibility.Collapsed : Visibility.Visible;
        StatusCenterIcon.Glyph = !hasResult ? "\uE9D9" : errors > 0 || canceled > 0 ? "\uE711" : "\uE73E";
        StatusCenterIcon.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[hasResult ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush"];
        StatusCenterBadge.Visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusCenterCount.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[errors > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush"];
        StatusCenterCount.Text = running.ToString();
        string label = running > 0 ? UiText.Format("RunningCount", running) + (errors > 0 ? UiText.Format("ErrorsSuffix", errors) : "")
            : errors > 0 ? UiText.Format("ErrorsCount", errors) : canceled > 0 ? UiText.Format("CanceledCount", canceled) : hasResult ? UiText.Format("UnreadCompleted", unread.Length) : UiText.Get("Operations");
        ToolTipService.SetToolTip(StatusCenterButton, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(StatusCenterButton, label);
        if (!_statusOpen) return;
        if (_statusClear is not null) _statusClear.IsEnabled = items.Any(item => !item.Active);
        foreach (var id in _statusCards.Keys.Except(items.Select(item => item.Id)).ToArray())
        {
            _statusRows.Children.Remove(_statusCards[id].Root);
            _statusCards.Remove(id);
        }
        if (_statusRows.Children.FirstOrDefault() is TextBlock) _statusRows.Children.Clear();
        foreach (var item in items.Reverse())
        {
            if (!_statusCards.TryGetValue(item.Id, out var card))
            {
                var body = new StackPanel { Spacing = 8 };
                card = (new Border { Child = body, Padding = new Thickness(12), BorderThickness = new Thickness(1),
                    BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"], CornerRadius = new CornerRadius(8), Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"] },
                    new TextBlock { MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold },
                    new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontSize = 12 },
                    new ProgressBar { Minimum = 0, Maximum = 100 }, new TextBlock { FontSize = 12, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis },
                    new FontIcon { FontSize = 16 }, new TextBlock { FontSize = 12 },
                    new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 12 }, Width = 28, Height = 28, Padding = new Thickness(0) },
                    new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16) });
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                card.IconBackground.Child = card.Icon;
                row.Children.Add(card.IconBackground);
                var heading = new StackPanel { Spacing = 3 };
                heading.Children.Add(card.Title); heading.Children.Add(card.State);
                Grid.SetColumn(heading, 1); row.Children.Add(heading);
                Grid.SetColumn(card.Dismiss, 2); row.Children.Add(card.Dismiss);
                ToolTipService.SetToolTip(card.Dismiss, UiText.Get("DismissResult"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card.Dismiss, UiText.Get("DismissResult"));
                var id = item.Id;
                card.Dismiss.Click += (_, _) => { OperationCenter.Dismiss(id); RefreshStatusCenter(force: true); };
                body.Children.Add(row); body.Children.Add(card.Summary); body.Children.Add(card.Progress);
                card.Detail.Visibility = Visibility.Collapsed;
                var details = card.Detail;
                var toggle = new Button { Content = UiText.Get("ShowDetails"), FontSize = 12, Padding = new Thickness(6, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Left };
                toggle.Click += (_, _) => {
                    bool expand = details.Visibility == Visibility.Collapsed;
                    details.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                    toggle.Content = expand ? UiText.Get("HideDetails") : UiText.Get("ShowDetails");
                };
                body.Children.Add(toggle); body.Children.Add(details);
                _statusCards.Add(item.Id, card);
                _statusRows.Children.Insert(0, card.Root);
            }
            card.Summary.Text = item.Destination.Length > 0 ? UiText.Get("DestinationPrefix") + System.IO.Path.GetFileName(item.Destination.TrimEnd('\\')) : item.Source.Split('\n')[0];
            card.Title.Text = UiText.OperationLabel(item.Title);
            card.State.Text = UiText.StateLabel(item.State) + (item.Active && item.Percent is { } percent ? $" · {percent:0}%" : "");
            string color = item.Active ? "AccentFillColorDefaultBrush" : item.State == "完了" ? "SystemFillColorSuccessBrush" : item.State == "中断" ? "TextFillColorSecondaryBrush" : "SystemFillColorCriticalBrush";
            var brush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[color];
            card.Icon.Foreground = brush;
            string backgroundColor = item.Active ? "SubtleFillColorSecondaryBrush" : item.State == "完了" ? "SystemFillColorSuccessBackgroundBrush"
                : item.State == "中断" ? "SubtleFillColorSecondaryBrush" : "SystemFillColorCriticalBackgroundBrush";
            card.IconBackground.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[backgroundColor];
            card.Icon.Glyph = item.Active ? "\uE895" : item.State == "完了" ? "\uE73E" : item.State == "中断" ? "\uE711" : "\uE7BA";
            card.Dismiss.Visibility = item.Active ? Visibility.Collapsed : Visibility.Visible;
            card.Detail.Text = UiText.Get("SourcePrefix") + item.Source + (item.Destination.Length > 0 ? UiText.Get("DestinationLine") + item.Destination : "")
                + (item.Error is null ? "" : "\n" + UiText.ErrorMessage(item.Error));
            card.Progress.IsIndeterminate = item.Active && item.Percent is null;
            card.Progress.Value = item.Percent ?? 0;
            card.Progress.Visibility = item.Active ? Visibility.Visible : Visibility.Collapsed;
        }
        if (items.Length == 0) _statusRows.Children.Add(new TextBlock { Text = UiText.Get("NoOperations") });
    }
}
