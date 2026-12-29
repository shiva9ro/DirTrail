using System;
using System.Collections.Generic;
using System.Linq;
using DirTrail.Services;
using DirTrail.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace DirTrail;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _statusHighlightTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private readonly StackPanel _statusRows = new() { Spacing = 10 };
    private readonly Dictionary<Guid, (Border Root, TextBlock Title, TextBlock Detail, ProgressBar Progress, TextBlock Summary, FontIcon Icon, TextBlock State, Button Dismiss, Button Cancel, Border IconBackground)> _statusCards = new();
    private OperationSnapshot[] _lastOperations = Array.Empty<OperationSnapshot>();
    private readonly HashSet<Guid> _reviewedResults = new();
    private bool _statusOpen;
    private Flyout? _statusFlyout;
    private ContentDialog? _operationDialog;
    private OperationPrompt? _displayedOperationPrompt;
    private OperationPrompt? _confirmationTimingPrompt;
    private readonly System.Diagnostics.Stopwatch _confirmationTiming = new();
    private int _confirmationRetries;
    private bool _statusClosed;
    private Button? _statusClear;
    private ScrollViewer? _statusScroll;
    private void InitializeStatusCenter()
    {
        LeftPane.OperationFailureDetailsRequested += (_, _) => OpenFailureDetails(LeftPane);
        RightPane.OperationFailureDetailsRequested += (_, _) => OpenFailureDetails(RightPane);
        _statusTimer.Tick += (_, _) => RefreshStatusCenter();
        _statusHighlightTimer.Tick += (_, _) => ClearStatusHighlight();
        _statusTimer.Start();
        Closed += (_, _) =>
        {
            _statusClosed = true;
            _statusTimer.Stop();
            _statusHighlightTimer.Stop();
            foreach (var item in OperationCenter.Snapshot().Where(item => item.Active))
            {
                ShellCopyService.Cancel(item.Id);
                if (item.Prompt is { } prompt) OperationCenter.Decide(item.Id, OperationDecision.Cancel, prompt);
            }
            _operationDialog?.Hide();
        };
        RefreshStatusCenter();
    }
    private void ClearStatusHighlight()
    {
        _statusHighlightTimer.Stop();
        StatusCenterHighlight.Visibility = Visibility.Collapsed;
    }
    private void StatusCenter_Click(object sender, RoutedEventArgs args) => OpenStatusCenter();

    private void OpenFailureDetails(FilePane pane)
    {
        if (pane.ExistingOperationFailureBanner is not { } notice) return;
        notice.IsOpen = false;
        OpenStatusCenter(notice.Tag is Guid id ? id : null);
    }

    private void OpenStatusCenter(Guid? operationId = null)
    {
        ClearStatusHighlight();
        var flyout = new Flyout();
        var content = new StackPanel { Spacing = 12, Width = Math.Max(180, Math.Min(440, WindowRoot.XamlRoot.Size.Width - 64)) };
        AutomationProperties.SetAutomationId(content, "StatusCenter.Flyout");
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock { Text = UiText.Get("Operations"), FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(header);
        // A new flyout must not attach a panel still parented to a previous ScrollViewer.
        if (_statusScroll is not null) _statusScroll.Content = null;
        _statusScroll = new ScrollViewer { Content = _statusRows, MaxHeight = Math.Max(100, Math.Min(420, WindowRoot.XamlRoot.Size.Height - 180)),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AutomationProperties.SetAutomationId(_statusScroll, "StatusCenter.Operations");
        content.Children.Add(_statusScroll);
        var clear = new Button { Content = UiText.Get("ClearCompleted"), FontSize = 12, Padding = new Thickness(8, 4, 8, 4) };
        AutomationProperties.SetAutomationId(clear, "StatusCenter.ClearCompleted");
        _statusClear = clear;
        clear.Click += (_, _) => { OperationCenter.ClearCompleted(); RefreshStatusCenter(force: true); };
        Grid.SetColumn(clear, 1); header.Children.Add(clear);
        flyout.Content = content;
        _statusFlyout = flyout;
        flyout.Closed += (_, _) =>
        {
            _statusOpen = false;
            _statusFlyout = null;
            OperationCenter.DismissDisplayed(_reviewedResults);
            _reviewedResults.Clear();
            if (!_statusClosed) RefreshStatusCenter(force: true);
        };
        _statusOpen = true;
        RefreshStatusCenter(force: true);
        if (operationId is { } id && _statusCards.TryGetValue(id, out var card))
        {
            card.Detail.Visibility = Visibility.Visible;
            if (card.Detail.Parent is StackPanel body && body.Children.OfType<Button>().LastOrDefault() is { } toggle)
                toggle.Content = UiText.Get("HideDetails");
            flyout.Opened += (_, _) =>
            {
                card.Root.StartBringIntoView();
                OperationCenter.Review(id);
                RefreshStatusCenter(force: true);
            };
        }
        flyout.ShowAt(StatusCenterButton);
    }

    private void ShowOperationFailure(OperationSnapshot operation)
    {
        var issue = operation.Issues!.FirstOrDefault(item => !item.Reviewed && item.ReasonKey is not null);
        string source = issue?.Path ?? operation.Source.Split('\n')[0];
        string? sourceFolder = string.IsNullOrEmpty(source) ? null : System.IO.Path.GetDirectoryName(source);
        bool Matches(FilePane pane) => pane.Visibility == Visibility.Visible &&
            (string.Equals(pane.CurrentPath, sourceFolder, StringComparison.OrdinalIgnoreCase) ||
             (!string.IsNullOrEmpty(operation.Destination) &&
              string.Equals(pane.CurrentPath, operation.Destination, StringComparison.OrdinalIgnoreCase)));
        var otherPane = ReferenceEquals(ActivePane, LeftPane) ? RightPane : LeftPane;
        var pane = Matches(ActivePane) || !Matches(otherPane) ? ActivePane : otherPane;
        var notice = pane.EnsureOperationFailureBanner();
        notice.Tag = operation.Id;
        var title = UiText.OperationLabel(operation.Title);
        notice.Title = operation.HasFailureHeadline ? title
            : UiText.Format(operation.CompletedItems > 0 ? "OperationPartialNotice" : "OperationFailureNotice", title);
        notice.Message = issue?.ReasonKey is { } key ? UiText.Get(key) : "";
        notice.IsOpen = true;
    }
    private async void ShowOperationConfirmation(OperationSnapshot item)
    {
        if (WindowRoot.XamlRoot is not { } root || item.Prompt is not { } prompt) return;
        if (!ReferenceEquals(_confirmationTimingPrompt, prompt))
        {
            _confirmationTimingPrompt = prompt;
            _confirmationTiming.Restart();
            _confirmationRetries = 0;
            AppLog.Write("operation-confirmation", $"id={item.Id:N} phase=ui-build-begin elapsedMs=0");
        }
        using var iconCancellation = new System.Threading.CancellationTokenSource();
        var dialog = BuildOperationDialog(prompt, root, iconCancellation.Token);
        dialog.Opened += (_, _) =>
        {
            prompt.WasShown = true;
            AppLog.Write("operation-confirmation",
                $"id={item.Id:N} phase=opened retries={_confirmationRetries} elapsedMs={_confirmationTiming.ElapsedMilliseconds}");
        };
        dialog.PrimaryButtonClick += (_, _) => AppLog.Write("operation-confirmation",
            $"id={item.Id:N} phase=button decision=Proceed elapsedMs={_confirmationTiming.ElapsedMilliseconds}");
        dialog.SecondaryButtonClick += (_, _) => AppLog.Write("operation-confirmation",
            $"id={item.Id:N} phase=button decision=Skip elapsedMs={_confirmationTiming.ElapsedMilliseconds}");
        dialog.CloseButtonClick += (_, _) => AppLog.Write("operation-confirmation",
            $"id={item.Id:N} phase=button decision=Cancel elapsedMs={_confirmationTiming.ElapsedMilliseconds}");
        _operationDialog = dialog;
        _displayedOperationPrompt = prompt;
        _statusFlyout?.Hide();
        var decision = OperationDecision.Cancel;
        bool retry = false;
        try
        {
            if (_confirmationRetries == 0)
                AppLog.Write("operation-confirmation", $"id={item.Id:N} phase=show-begin elapsedMs={_confirmationTiming.ElapsedMilliseconds}");
            decision = (await dialog.ShowAsync()) switch
            {
                ContentDialogResult.Primary => OperationDecision.Proceed,
                ContentDialogResult.Secondary => OperationDecision.Skip,
                _ => OperationDecision.Cancel
            };
            AppLog.Write("operation-confirmation", $"id={item.Id:N} phase=show-ended decision={decision} retries={_confirmationRetries} elapsedMs={_confirmationTiming.ElapsedMilliseconds}");
        }
        catch (Exception ex) when (ex.HResult is unchecked((int)0x8000000E) or unchecked((int)0x80000019))
        {
            // Another app dialog on this XamlRoot is still open. Retry on the next tick.
            retry = true;
            _confirmationRetries++;
            // Sample persistent dialog contention instead of logging every timer tick.
            if (_confirmationRetries == 1 || _confirmationRetries % 40 == 0)
                AppLog.Write("operation-confirmation", $"id={item.Id:N} phase=show-retry retries={_confirmationRetries} elapsedMs={_confirmationTiming.ElapsedMilliseconds}", ex);
        }
        catch (Exception ex) { AppLog.Write("operation-confirmation", $"id={item.Id:N} phase=show-failed elapsedMs={_confirmationTiming.ElapsedMilliseconds}", ex); }
        finally
        {
            iconCancellation.Cancel();
            _operationDialog = null;
            _displayedOperationPrompt = null;
            if (!retry)
            {
                OperationCenter.Decide(item.Id, decision, prompt);
                _confirmationTimingPrompt = null;
            }
        }
    }

    private void RefreshStatusCenter(bool force = false)
    {
        var items = OperationCenter.Snapshot();
        if (_displayedOperationPrompt is { } displayed &&
            !items.Any(item => ReferenceEquals(item.Prompt, displayed) && !item.CancellationRequested))
            _operationDialog?.Hide();
        if (_operationDialog is null && !_statusClosed &&
            items.LastOrDefault(item => item.Prompt is not null && !item.CancellationRequested) is { } pendingPrompt)
            ShowOperationConfirmation(pendingPrompt);
        if (!force && items.SequenceEqual(_lastOperations)) return;
        if (!_statusOpen && (items.Select(item => item.Id).Except(_lastOperations.Select(item => item.Id)).Any() ||
            items.Any(item => item.Prompt is not null && !_lastOperations.Any(old => old.Id == item.Id && old.Prompt == item.Prompt))))
        {
            _statusHighlightTimer.Stop();
            StatusCenterHighlight.Visibility = Visibility.Visible;
            _statusHighlightTimer.Start();
        }
        var newFailures = items.Where(item => !item.Active && item.HasUnreviewedProblems &&
            !_lastOperations.Any(old => old.Id == item.Id && !old.Active && old.HasProblems)).ToArray();
        _lastOperations = items;
        foreach (var failure in newFailures.Reverse()) ShowOperationFailure(failure);
        foreach (var pane in new[] { LeftPane, RightPane })
            if (pane.ExistingOperationFailureBanner is { IsOpen: true, Tag: Guid id } notice &&
                !items.Any(item => item.Id == id && item.HasUnreviewedProblems))
                notice.IsOpen = false;
        int waiting = items.Count(item => item.State == "待機中");
        int confirmation = items.Count(item => item.Prompt is not null);
        var active = items.Where(item => item.Active && item.State != "待機中" && item.Prompt is null).ToArray();
        int running = active.Length;
        int pending = running + waiting + confirmation;
        string waitingLabel = waiting > 0 ? UiText.Format("WaitingCount", waiting) : "";
        string confirmationLabel = confirmation > 0 ? UiText.Format("OperationConfirmationCount", confirmation) : "";
        StatusCenterWaiting.Text = string.Join(" · ", new[] { confirmationLabel, waitingLabel }.Where(label => label.Length > 0));
        StatusCenterWaiting.Visibility = waiting + confirmation > 0 ? Visibility.Visible : Visibility.Collapsed;
        var results = items.Where(item => !item.Active).ToArray();
        int errors = results.Count(item => item.HasUnreviewedProblems);
        int canceled = results.Count(item => item.State == "中断");
        int completed = results.Count(item => item.State == "完了");
        bool hasResult = errors + canceled + completed > 0;
        string resultColor = errors > 0 ? "SystemFillColorCriticalBrush" : completed > 0 ? "SystemFillColorSuccessBrush" : "SystemFillColorSolidNeutralBrush";
        StatusCenterRing.IsActive = running > 0;
        StatusCenterRing.IsIndeterminate = active.Any(item => item.Percent is null);
        StatusCenterRing.Value = running > 0 ? active.Average(item => item.Percent ?? 0) : 0;
        StatusCenterRing.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorAttentionBrush"];
        StatusCenterRing.Visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusCenterResultCircle.Visibility = pending == 0 && hasResult ? Visibility.Visible : Visibility.Collapsed;
        StatusCenterResultCircle.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[resultColor];
        StatusCenterIcon.Visibility = pending > 0 ? Visibility.Collapsed : Visibility.Visible;
        StatusCenterIcon.Glyph = errors > 0 ? "\uE7BA" : completed > 0 ? "\uE73E" : hasResult ? "\uE71A" : "\uE9D9";
        StatusCenterIcon.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[hasResult ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush"];
        StatusCenterBadge.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
        StatusCenterCount.Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[errors > 0 ? "SystemFillColorCriticalBrush" : "TextFillColorPrimaryBrush"];
        StatusCenterCount.Text = pending > 99 ? "99+" : pending.ToString();
        var counts = new List<string>();
        if (running > 0) counts.Add(UiText.Format("RunningCount", running));
        if (confirmation > 0) counts.Add(confirmationLabel);
        if (waiting > 0) counts.Add(waitingLabel);
        if (errors > 0) counts.Add(UiText.Format("ErrorsCount", errors));
        if (canceled > 0) counts.Add(UiText.Format("CanceledCount", canceled));
        if (completed > 0) counts.Add(UiText.Format("UnreadCompleted", completed));
        string label = counts.Count > 0 ? string.Join(" · ", counts) : UiText.Get("Operations");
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
                    new Button { FontSize = 12, Padding = new Thickness(8, 4, 8, 4) },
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
                Grid.SetColumn(card.Cancel, 2); row.Children.Add(card.Cancel);
                ToolTipService.SetToolTip(card.Dismiss, UiText.Get("DismissResult"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(card.Dismiss, UiText.Get("DismissResult"));
                var id = item.Id;
                string cardId = $"StatusCenter.Operation.{id:N}";
                AutomationProperties.SetAutomationId(card.Root, cardId);
                AutomationProperties.SetAutomationId(card.Title, $"{cardId}.Title");
                AutomationProperties.SetAutomationId(card.State, $"{cardId}.State");
                AutomationProperties.SetAutomationId(card.Summary, $"{cardId}.Summary");
                AutomationProperties.SetAutomationId(card.Progress, $"{cardId}.Progress");
                AutomationProperties.SetAutomationId(card.Detail, $"{cardId}.Details");
                AutomationProperties.SetAutomationId(card.Cancel, $"{cardId}.Cancel");
                AutomationProperties.SetAutomationId(card.Dismiss, $"{cardId}.Dismiss");
                card.Cancel.Click += (_, _) =>
                {
                    OperationCenter.Decide(id, OperationDecision.Cancel);
                    ShellCopyService.Cancel(id);
                    RefreshStatusCenter(force: true);
                };
                card.Dismiss.Click += (_, _) => { OperationCenter.Dismiss(id); RefreshStatusCenter(force: true); };
                body.Children.Add(row); body.Children.Add(card.Summary); body.Children.Add(card.Progress);
                card.Detail.Visibility = Visibility.Collapsed;
                var details = card.Detail;
                var toggle = new Button { Content = UiText.Get("ShowDetails"), FontSize = 12, Padding = new Thickness(6, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetAutomationId(toggle, $"{cardId}.ToggleDetails");
                toggle.Click += (_, _) => {
                    bool expand = details.Visibility == Visibility.Collapsed;
                    details.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                    toggle.Content = expand ? UiText.Get("HideDetails") : UiText.Get("ShowDetails");
                    if (expand)
                    {
                        OperationCenter.Review(id);
                        RefreshStatusCenter(force: true);
                    }
                };
                body.Children.Add(toggle); body.Children.Add(details);
                _statusCards.Add(item.Id, card);
                _statusRows.Children.Insert(0, card.Root);
            }
            card.Summary.Text = item.Destination.Length > 0 ? UiText.Get("DestinationPrefix") + System.IO.Path.GetFileName(item.Destination.TrimEnd('\\')) : item.Source.Split('\n')[0];
            card.Title.Text = UiText.OperationLabel(item.Title);
            card.State.Text = item.Active && item.CancellationRequested ? UiText.Get("OperationCanceling")
                : item.Prompt is not null ? UiText.Get("OperationConfirmation")
                : item.State == "中断" ? UiText.Get("OperationCanceledResult")
                : UiText.StateLabel(item.State) + (item.Active && item.Percent is { } percent ? $" · {percent:0}%" : "");
            if (!item.Active && item.Issues?.Length > 0)
                card.State.Text += " · " + UiText.Format("OperationDetailCount", item.Issues.Length);
            if (item.State == "中断" && item.CompletedItems > 0)
                card.State.Text += " · " + UiText.Format("OperationItemsCompleted", item.CompletedItems);
            string color = item.Active ? "AccentFillColorDefaultBrush" : item.HasProblems ? "SystemFillColorCriticalBrush"
                : item.State == "完了" ? "SystemFillColorSuccessBrush" : "TextFillColorSecondaryBrush";
            var brush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[color];
            card.Icon.Foreground = brush;
            string backgroundColor = item.Active ? "SubtleFillColorSecondaryBrush" : item.HasProblems ? "SystemFillColorCriticalBackgroundBrush"
                : item.State == "完了" ? "SystemFillColorSuccessBackgroundBrush" : "SubtleFillColorSecondaryBrush";
            card.IconBackground.Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources[backgroundColor];
            bool isWaiting = item.State == "待機中";
            card.Icon.Glyph = isWaiting ? "\uE823" : item.Active ? "\uE895" : item.HasProblems ? "\uE7BA"
                : item.State == "完了" ? "\uE73E" : item.Title switch
                {
                    "コピー" => "\uE8C8",
                    "移動" => "\uE8DE",
                    "削除" => "\uE74D",
                    _ => "\uE71A"
                };
            card.Dismiss.Visibility = item.Active ? Visibility.Collapsed : Visibility.Visible;
            card.Cancel.Visibility = item.Active && (item.CanCancel || item.Prompt is not null) ? Visibility.Visible : Visibility.Collapsed;
            card.Cancel.IsEnabled = !item.CancellationRequested;
            card.Cancel.Content = UiText.Get(isWaiting || item.Prompt is not null ? "Cancel" : "StopOperation");
            card.Detail.Text = UiText.Get("SourcePrefix") + item.Source + (item.Destination.Length > 0 ? UiText.Get("DestinationLine") + item.Destination : "");
            if (item.Issues is { Length: > 0 } issues)
                card.Detail.Text += "\n\n" + string.Join("\n", issues.Select(issue => UiText.Format(issue.Kind switch
                {
                    OperationIssueKind.UserSkipped => "OperationUserSkipped",
                    OperationIssueKind.Unsupported => "OperationUnsupported",
                    _ => "OperationFailedDetail"
                }, UiText.ErrorMessage(issue.Message))));
            if (!item.Active && !item.HasProblems)
                _reviewedResults.Add(item.Id);
            card.Progress.IsIndeterminate = item.Active && !isWaiting && item.Percent is null;
            card.Progress.Value = item.Percent ?? 0;
            card.Progress.Visibility = item.Active && !isWaiting && item.Prompt is null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (items.Length == 0) _statusRows.Children.Add(new TextBlock { Text = UiText.Get("NoOperations") });
    }
}
