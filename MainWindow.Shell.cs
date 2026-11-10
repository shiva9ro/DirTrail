using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private string ZoxideExecutable() => string.IsNullOrWhiteSpace(_preferences.ZoxidePath)
        ? ZoxideService.FindExecutable() ?? throw new FileNotFoundException(UiText.Get("ZoxideExecutableMissing"))
        : _preferences.ZoxidePath;

    private void Shell_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { Shell_Click(this, new RoutedEventArgs()); args.Handled = true; }
    private void Shell_Click(object sender, RoutedEventArgs e)
    {
        if (!_sessionReady || _dialogOpen) return;
        var pane = _menuPane ?? ActivePane;
        if (pane.IsPortableLocation || string.IsNullOrEmpty(pane.CurrentPath)) return;
        try
        {
            string? zo = string.IsNullOrEmpty(_preferences.ZoxidePath) ? ZoxideService.FindExecutable() : _preferences.ZoxidePath;
            if (zo is not null && !File.Exists(zo)) throw new FileNotFoundException(UiText.Get("ZoxideConfiguredMissing"), zo);
            ShellLauncher.Open(pane.CurrentPath, zo, _preferences.PowerShellPath);
        }
        catch (Exception ex) { ReportError(UiText.Get("PowerShellFailed"), ex); }
    }

    private async void FolderApp_Click(object sender, RoutedEventArgs e)
    {
        if (!_sessionReady || _dialogOpen) return;
        var pane = ActivePane;
        if (pane.IsPortableLocation || string.IsNullOrEmpty(pane.CurrentPath) || NetworkShares.IsServer(pane.CurrentPath)) return;
        string folder = pane.CurrentPath, executable = _preferences.FolderAppPath, arguments = _preferences.FolderAppArguments;
        try { await Task.Run(() => FolderAppLauncher.Open(executable, arguments, folder)); }
        catch (Exception ex) { ReportError(UiText.Get("FolderAppFailed"), ex); }
    }

    private async Task<bool> HandleAddressCommandAsync(Views.FilePane pane, string input)
    {
        var command = AddressCommand.Parse(input);
        if (command is null) return false;
        ZoxideService.Log($"address input={input} current={pane.CurrentPath}");
        if (!_sessionReady || _dialogOpen) return true;
        if (command.Interactive)
        {
            await ShowLocationAsync(pane, string.Join(" ", command.Words), zoxideOnly: true);
            return true;
        }
        if (command.Words.Length == 0) { pane.NavigateTo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)); return true; }
        if (command.Words.Length == 1 && command.Words[0] == "-") { pane.GoBack(); return true; }
        int version = pane.NavigationVersion;
        int request = pane.AddressInputVersion;
        string current = pane.CurrentPath;
        if (command.Words.Length == 1)
        {
            string word = Environment.ExpandEnvironmentVariables(command.Words[0]);
            if (word == "~") word = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string candidate = Path.GetFullPath(word, current);
            if (await DirectoryWork.RunAsync(() => Directory.Exists(candidate), _zoxideShutdown.Token))
            {
                if (pane.NavigationVersion == version && pane.AddressInputVersion == request) pane.NavigateTo(candidate);
                return true;
            }
        }
        if (SearchTools.Resolve("zoxide", _preferences.ZoxidePath) is null)
        {
            pane.ShowToolSetupNotice(UiText.Get("ZoxideSetupRequired"), async () => { Activate(); await ShowSettingsAsync("外部ツール"); });
            return true;
        }
        string? target = await new ZoxideService(ZoxideExecutable()).ResolveAsync(command.Words, current, _zoxideShutdown.Token);
        ZoxideService.Log($"resolved target={target ?? "(none)"}");
        if (pane.NavigationVersion != version || pane.AddressInputVersion != request) return true;
        if (target is null) throw new DirectoryNotFoundException(UiText.Get("ZoxideNoMatch"));
        pane.NavigateTo(target);
        return true;
    }
}
