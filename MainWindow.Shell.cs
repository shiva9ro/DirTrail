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
    private string ZoxideExecutable() => SearchTools.ResolveBundled("zoxide", _preferences.ZoxidePath)
        ?? throw new FileNotFoundException(UiText.Get("ZoxideExecutableMissing"));

    private void Shell_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    { Shell_Click(this, new RoutedEventArgs()); args.Handled = true; }
    private async void Shell_Click(object sender, RoutedEventArgs e)
    {
        if (!_sessionReady || _dialogOpen) return;
        var pane = _menuPane ?? ActivePane;
        if (pane.IsPortableLocation || string.IsNullOrEmpty(pane.CurrentPath)) return;
        string directory = pane.CurrentPath;
        string configuredShell = _preferences.PowerShellPath;
        string? zoxidePath = _preferences.ZoxideRecordVisits ? _preferences.ZoxidePath : null;
        try
        {
            string? zo = null;
            if (zoxidePath is not null)
            {
                bool packaged = ShellRegistration.SupportsMenu;
                zo = await Task.Run(() => ShellLauncher.PrepareZoxide(zoxidePath, packaged));
            }
            ShellLauncher.Open(directory, zo, configuredShell, PowerShellZoxideProfile.DataDirectory);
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
        if (SearchTools.ResolveBundled("zoxide", _preferences.ZoxidePath) is null)
        {
            pane.ShowZoxideUnavailableNotice(UiText.Get("ZoxideSetupRequired"));
            return true;
        }
        string? target = await new ZoxideService(ZoxideExecutable(), PowerShellZoxideProfile.DataDirectory).ResolveAsync(command.Words, current, _zoxideShutdown.Token);
        ZoxideService.Log($"resolved target={target ?? "(none)"}");
        if (pane.NavigationVersion != version || pane.AddressInputVersion != request) return true;
        if (target is null) throw new DirectoryNotFoundException(UiText.Get("ZoxideNoMatch"));
        pane.NavigateTo(target);
        return true;
    }
}
