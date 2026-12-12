using System;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private static void ArrangeSettingsToggles(Panel panel)
    {
        for (int i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i] is ToggleSwitch toggle)
            {
                string label = toggle.Header?.ToString() ?? "";
                toggle.Header = null;
                toggle.VerticalAlignment = VerticalAlignment.Center;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, label);
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                panel.Children.RemoveAt(i);
                Grid.SetColumn(toggle, 1); row.Children.Add(toggle);
                panel.Children.Insert(i, row);
            }
            else if (panel.Children[i] is Panel child) ArrangeSettingsToggles(child);
            else if (panel.Children[i] is Expander { Content: Panel expanded }) ArrangeSettingsToggles(expanded);
        }
    }

    private (Action Cancel, Func<bool> IsRemoving) AddHistoryCleanup(StackPanel panel)
    {
        var scan = new Button { Content = UiText.Get("SettingsScanHistory") };
        var cancel = new Button { Content = UiText.Get("Cancel"), Visibility = Visibility.Collapsed };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var candidates = new ListView { SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 200, Visibility = Visibility.Collapsed };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(candidates, UiText.Get("SettingsMissingHistory"));
        var shared = new CheckBox { Content = new TextBlock { Text = UiText.Get("SettingsRemoveSharedHistory"), TextWrapping = TextWrapping.Wrap }, Visibility = Visibility.Collapsed };
        var remove = new Button { Content = UiText.Get("SettingsRemoveSelectedHistory"), Visibility = Visibility.Collapsed, IsEnabled = false };
        candidates.SelectionChanged += (_, _) => remove.IsEnabled = candidates.SelectedItems.Count > 0;
        CancellationTokenSource? cancellation = null;
        bool removing = false;
        scan.Click += async (_, _) =>
        {
            scan.IsEnabled = false; cancel.Visibility = Visibility.Visible;
            remove.Visibility = shared.Visibility = candidates.Visibility = Visibility.Collapsed;
            var missing = new System.Collections.Generic.List<string>();
            var unavailableRoots = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] all = SharedTree.HistoryPaths;
            string[] paths = all.Take(1000).ToArray();
            int checkedCount = 0, unknown = 0;
            using var source = new CancellationTokenSource();
            cancellation = source;
            try
            {
                foreach (string path in paths)
                {
                    source.Token.ThrowIfCancellationRequested();
                    string root = Path.GetPathRoot(path) ?? path;
                    try
                    {
                        if (unavailableRoots.Contains(root)) unknown++;
                        else if (await DirectoryWork.RunAsync(() => HistoryCleanup.IsMissing(path), source.Token,
                            network: path.StartsWith(@"\\", StringComparison.Ordinal))) missing.Add(path);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { unknown++; unavailableRoots.Add(root); }
                    checkedCount++;
                    status.Text = UiText.Format("SettingsHistoryScanResult", checkedCount, all.Length, missing.Count, unknown);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                cancellation = null; scan.IsEnabled = true; cancel.Visibility = Visibility.Collapsed;
                status.Text = UiText.Format("SettingsHistoryScanResult", checkedCount, all.Length, missing.Count, unknown);
                candidates.ItemsSource = missing; candidates.SelectAll();
                candidates.Visibility = remove.Visibility = shared.Visibility = missing.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
        };
        cancel.Click += (_, _) => cancellation?.Cancel();
        remove.Click += async (_, _) =>
        {
            string[] paths = candidates.SelectedItems.Cast<string>().ToArray();
            removing = true;
            scan.IsEnabled = candidates.IsEnabled = shared.IsEnabled = remove.IsEnabled = false;
            try
            {
                await SharedTree.RemoveHistoryAsync(paths, shared.IsChecked == true);
                candidates.ItemsSource = candidates.Items.Cast<string>().Except(paths, StringComparer.OrdinalIgnoreCase).ToArray();
                status.Text = UiText.Format("SettingsHistoryRemoved", paths.Length);
            }
            catch (Exception ex) { status.Text = UiText.ErrorMessage(ex.Message); }
            finally { removing = false; scan.IsEnabled = candidates.IsEnabled = shared.IsEnabled = true; remove.IsEnabled = candidates.SelectedItems.Count > 0; }
        };
        panel.Children.Add(scan); panel.Children.Add(cancel);
        panel.Children.Add(new TextBlock { Text = UiText.Get("SettingsHistoryScanHelp"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = UiText.Get("HistoryLocalRemovalHelp"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(status); panel.Children.Add(candidates); panel.Children.Add(shared); panel.Children.Add(remove);
        return (() => cancellation?.Cancel(), () => removing);
    }

    private sealed class SettingsField(StackPanel page, UIElement control, TextBlock status, Func<string> capture)
    {
        internal StackPanel Page { get; } = page;
        internal UIElement Control { get; } = control;
        internal TextBlock Status { get; } = status;
        private readonly SettingsDraft _draft = new(capture);
        internal string Capture() => _draft.Capture();
        internal string Saved { get => _draft.Saved; set => _draft.Saved = value; }
        internal bool Dirty => _draft.Dirty;
        internal Func<Task> Save { get; set; } = () => Task.CompletedTask;
        internal Action Watch { get; set; } = () => { };
    }

    private void AddBrowse(StackPanel parent, TextBox input, bool folder, Func<Task>? selected = null, Action<bool>? picking = null, string? automationId = null)
    {
        var button = new Button { Content = UiText.Get("SettingsBrowse"), IsEnabled = input.IsEnabled };
        if (automationId is not null)
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, automationId);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        input.IsEnabledChanged += (_, _) => button.IsEnabled = input.IsEnabled;
        button.Click += async (_, _) =>
        {
            picking?.Invoke(true);
            button.IsEnabled = false;
            try
            {
                string? path;
                var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(WinRT.Interop.WindowNative.GetWindowHandle(_settingsWindow ?? this));
                if (folder)
                    path = (await new Microsoft.Windows.Storage.Pickers.FolderPicker(windowId).PickSingleFolderAsync())?.Path;
                else
                {
                    var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(windowId);
                    picker.FileTypeFilter.Add(".exe");
                    path = (await picker.PickSingleFileAsync())?.Path;
                }
                if (!string.IsNullOrEmpty(path))
                {
                    input.Text = path;
                    input.Focus(FocusState.Programmatic);
                    if (selected is not null) await selected();
                }
                status.Text = "";
            }
            catch (Exception ex) { status.Text = UiText.ErrorMessage(ex.Message); }
            finally { picking?.Invoke(false); button.IsEnabled = input.IsEnabled; }
        };
        parent.Children.Add(button); parent.Children.Add(status);
    }

    private static void UpdateMoveButtons(StackPanel panel)
    {
        var rows = panel.Children.OfType<Grid>().ToArray();
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            string label = row.Children[0] switch
            {
                CheckBox { Content: TextBlock text } => text.Text,
                TextBlock text => text.Text,
                _ => row.Tag?.ToString() ?? ""
            };
            var buttons = row.Children.OfType<Button>().ToArray();
            for (int j = 0; j < buttons.Length; j++)
            {
                var button = buttons[j];
                string name = UiText.Format(j == 0 ? "NewItemMoveUp" : "NewItemMoveDown", label);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
                ToolTipService.SetToolTip(button, name);
                button.IsEnabled = j == 0 ? i > 0 : i < rows.Length - 1;
            }
        }
    }

    private static Func<bool> AddPowerShellProfileSetting(StackPanel panel)
    {
        var toggle = new ToggleSwitch { Header = UiText.Get("SettingsPowerShellZoxide"), IsEnabled = false };
        var explanation = new TextBlock { Text = UiText.Get("SettingsPowerShellZoxideHelp"), TextWrapping = TextWrapping.Wrap };
        var status = new TextBlock { Text = UiText.Get("Checking"), TextWrapping = TextWrapping.Wrap };
        var retry = new Button { Content = UiText.Get("Redetect") };
        bool refreshing = false, changing = false;
        async Task RefreshAsync()
        {
            refreshing = true; toggle.IsEnabled = retry.IsEnabled = false;
            try
            {
                bool enabled = await Task.Run(PowerShellZoxideProfile.ReadEnabled);
                toggle.IsOn = enabled;
                toggle.IsEnabled = true;
            }
            finally { refreshing = false; retry.IsEnabled = true; }
        }
        async Task CheckAsync()
        {
            status.Text = UiText.Get("Checking");
            try { await RefreshAsync(); status.Text = ""; }
            catch (Exception ex) { status.Text = UiText.Get("RegistrationCheckFailed") + UiText.ErrorMessage(ex.Message); }
        }
        toggle.Toggled += async (_, _) =>
        {
            if (refreshing || changing) return;
            changing = true;
            bool enabled = toggle.IsOn;
            toggle.IsEnabled = retry.IsEnabled = false;
            status.Text = UiText.Get("Changing");
            string result;
            try
            {
                await Task.Run(() => PowerShellZoxideProfile.SetEnabled(enabled));
                result = UiText.Get("ZoxideProfileUpdated");
            }
            catch (Exception ex) { result = UiText.ErrorMessage(ex.Message); }
            try
            {
                await RefreshAsync();
                if (toggle.IsOn != enabled) result += " " + UiText.Get("RegistrationUnconfirmed");
            }
            catch (Exception ex) { result += " " + UiText.Get("RegistrationCheckFailed") + UiText.ErrorMessage(ex.Message); }
            finally { changing = false; }
            status.Text = result;
        };
        retry.Click += async (_, _) => await CheckAsync();
        panel.Children.Add(toggle); panel.Children.Add(explanation); panel.Children.Add(status); panel.Children.Add(retry);
        _ = CheckAsync();
        return () => refreshing || changing;
    }
}
