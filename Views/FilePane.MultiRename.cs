using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DirTrail.Models;
using DirTrail.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DirTrail.Views;

public sealed partial class FilePane
{
    private async Task MultiRenameAsync(FileItem[] entries)
    {
        var order = _items.Select((item, index) => (item.FullPath, index)).ToDictionary(x => x.FullPath, x => x.index, StringComparer.OrdinalIgnoreCase);
        entries = entries.OrderBy(item => order.TryGetValue(item.FullPath, out var index) ? index : int.MaxValue).ToArray();
        var sources = entries.Select(item => new RenameSource(item.FullPath, item.IsDirectory)).ToArray();
        var date = DateTime.Now;
        var find = new TextBox { Header = UiText.Get("RenameFind") };
        var replace = new TextBox { Header = UiText.Get("RenameReplace") };
        var regex = new CheckBox { Content = UiText.Get("Regex") };
        var matchCase = new CheckBox { Content = UiText.Get("MatchCase") };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        options.Children.Add(regex); options.Children.Add(matchCase);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var preview = new ListView { SelectionMode = ListViewSelectionMode.None, MaxHeight = 260 };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(find); panel.Children.Add(replace); panel.Children.Add(options);
        panel.Children.Add(new TextBlock { Text = UiText.Get("RenameTokens"), TextWrapping = TextWrapping.Wrap, FontSize = 12 });
        panel.Children.Add(new TextBlock { Text = UiText.Get("RenameBeforeAfter") });
        panel.Children.Add(preview); panel.Children.Add(error);
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = UiText.Format("MultiRenameTitle", entries.Length),
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(180, XamlRoot.Size.Height - 200) },
            PrimaryButtonText = UiText.Get("Change"), CloseButtonText = UiText.Get("CancelDialog"), IsPrimaryButtonEnabled = false };
        RenameChange[] plan = Array.Empty<RenameChange>();
        void Update()
        {
            try
            {
                plan = MultiRenamePlan.Create(sources, find.Text, replace.Text, regex.IsChecked == true, matchCase.IsChecked == true, date);
                preview.ItemsSource = plan.Select(p => $"{Path.GetFileName(p.Source)} → {p.Name}").ToArray();
                int changed = plan.Count(p => p.Changed);
                error.Text = UiText.Format("RenamePlannedCount", changed);
                dialog.IsPrimaryButtonEnabled = changed > 0;
            }
            catch (Exception ex) when (ex is ArgumentException or System.Text.RegularExpressions.RegexMatchTimeoutException)
            {
                plan = Array.Empty<RenameChange>(); preview.ItemsSource = null;
                error.Text = UiText.ErrorMessage(ex.Message); dialog.IsPrimaryButtonEnabled = false;
            }
        }
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        debounce.Tick += (_, _) => { debounce.Stop(); Update(); };
        void Changed() { dialog.IsPrimaryButtonEnabled = false; debounce.Stop(); debounce.Start(); }
        find.TextChanged += (_, _) => Changed(); replace.TextChanged += (_, _) => Changed();
        regex.Checked += (_, _) => Changed(); regex.Unchecked += (_, _) => Changed();
        matchCase.Checked += (_, _) => Changed(); matchCase.Unchecked += (_, _) => Changed();
        // Validate the full destination set off the UI thread before allowing any rename.
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                Update();
                if (!dialog.IsPrimaryButtonEnabled) { args.Cancel = true; return; }
                find.IsEnabled = replace.IsEnabled = regex.IsEnabled = matchCase.IsEnabled = false;
                var changes = plan.Where(p => p.Changed).ToArray();
                await DirectoryWork.RunAsync(() =>
                {
                    foreach (var change in changes)
                    {
                        if (!File.Exists(change.Source) && !Directory.Exists(change.Source)) throw new IOException(UiText.Get("TargetMissingPrefix") + change.Source);
                        if (!string.Equals(change.Source, change.Destination, StringComparison.OrdinalIgnoreCase) &&
                            (File.Exists(change.Destination) || Directory.Exists(change.Destination)))
                            throw new IOException(UiText.Get("NameExistsPrefix") + change.Name);
                    }
                    return true;
                });
            }
            catch (Exception ex) { args.Cancel = true; error.Text = UiText.ErrorMessage(ex.Message); }
            finally { find.IsEnabled = replace.IsEnabled = regex.IsEnabled = matchCase.IsEnabled = true; deferral.Complete(); }
        };
        ContentDialogResult result;
        try { Update(); result = await dialog.ShowAsync(); }
        finally { debounce.Stop(); }
        if (result != ContentDialogResult.Primary) return;
        var pending = plan.Where(change => change.Changed).ToArray();
        var filePaths = entries.Where(item => !item.IsDirectory).Select(item => item.FullPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var extensionChanges = pending
            .Where(change => filePaths.Contains(change.Source) && ShellCopyService.ChangesExtension(change.Source, change.Name))
            .ToArray();
        var approvedPaths = extensionChanges.Select(change => change.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _copyInProgress = true;
        int completed = 0;
        try
        {
            if (extensionChanges.Length > 0)
            {
                var prompt = new OperationPrompt("MultiRenameExtensionPrompt", "Rename", approvedPaths.ToArray(),
                    Items: extensionChanges.Select(change => new OperationPromptItem(change.Source, change.Destination, false)).ToArray());
                var confirmation = MainWindow.BuildOperationDialog(prompt, XamlRoot, System.Threading.CancellationToken.None);
                if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;
            }
            foreach (var change in pending)
            {
                if (!await ShellCopyService.RenameAsync(change.Source, change.Name, OwnerWindowHandle, approvedPaths.Contains(change.Source)))
                { PaneStatus.Text = UiText.Get("MultiRenameCanceled") + " · " + UiText.Format("RenameCompletedCount", completed); return; }
                completed++;
            }
            PaneStatus.Text = UiText.Get("MultiRenameCompleted");
        }
        catch (Exception ex) { OperationCenter.ReportFailure(UiText.Get("MultiRenameStopped"), UiText.Format("RenameErrorCount", completed, UiText.ErrorMessage(ex.Message)), ex); }
        finally { _copyInProgress = false; NotifyChanges(sources.Select(s => s.Path).ToArray()); }
    }
}
