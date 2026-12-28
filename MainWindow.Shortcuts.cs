using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Controls;
using Windows.System;
using Windows.UI.Core;

namespace DirTrail;

public sealed partial class MainWindow
{
    // VK_OEM_COMMA is not a named Windows.System.VirtualKey on all SDK versions.
    private const VirtualKey CommaKey = (VirtualKey)0xBC;

    private void InitializeAdditionalShortcuts()
    {
        var settings = new KeyboardAccelerator { Key = CommaKey, Modifiers = VirtualKeyModifiers.Control };
        settings.Invoked += AdditionalShortcut_Invoked;
        WindowRoot.KeyboardAccelerators.Add(settings);
    }

    private bool CanInvokeAdditionalShortcut(Views.FilePane pane) =>
        _sessionReady && !_dialogOpen && !_settingsOpening && !pane.IsOperationBusy && !pane.IsTabSwitching;

    private bool HasShortcutTextFocus() =>
        WindowRoot.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is TextBox;

    private Task InvokeRelativeTabShortcutAsync(VirtualKey key)
    {
        var pane = ActivePane;
        if (!CanInvokeAdditionalShortcut(pane) || HasShortcutTextFocus()) return Task.CompletedTask;
        return pane.SelectRelativeTabAsync(key == VirtualKey.PageUp ? -1 : 1);
    }

    private async void WindowRoot_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled) return;

        static bool IsDown(VirtualKey key) =>
            (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;

        if (e.Key == VirtualKey.F6)
        {
            if (!IsDown(VirtualKey.Control) && !IsDown(VirtualKey.Menu) &&
                !IsDown(VirtualKey.LeftWindows) && !IsDown(VirtualKey.RightWindows))
                e.Handled = MoveFocusRegion(IsDown(VirtualKey.Shift));
            return;
        }
        if (e.Key is not (VirtualKey.PageUp or VirtualKey.PageDown) || HasShortcutTextFocus()) return;

        if (!IsDown(VirtualKey.Control) || IsDown(VirtualKey.Shift) || IsDown(VirtualKey.Menu) ||
            IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows)) return;

        // Handle the shortcut before ListView consumes it for item navigation.
        // The accelerator remains available when there is no focused element.
        e.Handled = true;
        await InvokeRelativeTabShortcutAsync(e.Key);
    }

    private async void AdditionalShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (sender.Key == VirtualKey.F6)
        {
            args.Handled = MoveFocusRegion(sender.Modifiers == VirtualKeyModifiers.Shift);
            return;
        }
        args.Handled = true;
        if (sender.Key == VirtualKey.F11)
        {
            ToggleFullScreen();
            return;
        }
        if (sender.Key is VirtualKey.PageUp or VirtualKey.PageDown)
        {
            await InvokeRelativeTabShortcutAsync(sender.Key);
            return;
        }
        var pane = ActivePane;
        if (!CanInvokeAdditionalShortcut(pane)) return;
        // Address/search fields keep their text-editing context; the explicit
        // address and search shortcuts can still focus their destination.
        if (HasShortcutTextFocus())
        {
            bool focusesInput = sender.Key is VirtualKey.D or VirtualKey.E or VirtualKey.F3 ||
                (sender.Key == VirtualKey.F4 && sender.Modifiers == VirtualKeyModifiers.None);
            // The history search is inside the sidebar being hidden; return its focus to the list.
            bool hidesFocusedSidebar = sender.Key == VirtualKey.B && _sidebarVisible && WindowRoot.XamlRoot is { } root &&
                IsWithinFocusScope(FocusManager.GetFocusedElement(root) as Microsoft.UI.Xaml.DependencyObject, SharedTree);
            if (!focusesInput && !hidesFocusedSidebar) return;
        }

        if (sender.Modifiers == VirtualKeyModifiers.Menu)
        {
            switch (sender.Key)
            {
                case VirtualKey.D: pane.FocusAddress(); break;
                case VirtualKey.P: SetPreviewVisible(!_previewVisible); break;
                case VirtualKey.N:
                    if (NewCommand.IsEnabled) pane.ShowNewMenu(NewCommand, keyboard: true);
                    break;
                case VirtualKey.C: await pane.TransferSelectedByKeyboardAsync(move: false); break;
                case VirtualKey.M: await pane.TransferSelectedByKeyboardAsync(move: true); break;
            }
            return;
        }

        if (sender.Modifiers == (VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift))
        {
            int mode = sender.Key switch
            {
                VirtualKey.Number1 => 4,
                VirtualKey.Number2 => 3,
                VirtualKey.Number3 => 2,
                VirtualKey.Number5 => 1,
                VirtualKey.Number6 => 0,
                _ => -1
            };
            if (mode >= 0) pane.SetViewMode(mode);
            return;
        }

        if (sender.Modifiers == VirtualKeyModifiers.Control &&
            (int)sender.Key >= (int)VirtualKey.Number1 && (int)sender.Key <= (int)VirtualKey.Number9)
        {
            await pane.SelectNumberedTabAsync((int)sender.Key - (int)VirtualKey.Number1);
            return;
        }

        switch (sender.Key)
        {
            case VirtualKey.B: SetSidebarVisible(!_sidebarVisible); break;
            case VirtualKey.E:
            case VirtualKey.F3:
                Search_Invoked(sender, args);
                break;
            case VirtualKey.F4:
                if (sender.Modifiers == VirtualKeyModifiers.Control) await pane.CloseActiveTabAsync();
                else pane.FocusAddress();
                break;
            case VirtualKey.R: pane.RefreshLocation(); break;
            case VirtualKey.H: pane.SetHiddenVisibility(!pane.ShowHidden, pane.ShowSystem); break;
            case CommaKey: await ShowSettingsAsync(); break;
        }
    }
}
