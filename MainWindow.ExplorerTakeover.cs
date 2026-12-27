using System;
using System.Threading;
using System.Threading.Tasks;
using DirTrail.Services;

namespace DirTrail;

public sealed partial class MainWindow
{
    private ExplorerTakeover? _explorerTakeover;
    private bool CanTakeOverExplorer() => _sessionReady && !_closing && !_endingSession &&
        !_dialogOpen && !_settingsOpening && _settingsWindow is null && !_externalOpenRunning &&
        ActivePane.CanAcceptExternalOpen;

    private void ApplyExplorerTakeover(bool throwOnError)
    {
        try
        {
            // The installed app follows the verified Shell registration. Profiles that
            // cannot register with Windows retain the local-only capture option.
            bool enabled = _preferences.ExplorerTakeoverEnabled;
            if (ShellRegistration.SupportsMenu)
            {
                var registration = ShellRegistration.ReadStatus();
                enabled = registration.Default == "DirTrail";
                if (registration.Incomplete)
                    AppLog.Write("explorer-takeover", "registration incomplete; capture disabled");
            }
            if (!enabled) { DisposeExplorerTakeover(); return; }
            _explorerTakeover ??= new(DispatcherQueue, CanTakeOverExplorer, TransferExplorerAsync, IsExplorerRequestCommitted);
            _explorerTakeover.SetEarlyEnabled(true);
        }
        catch (Exception ex)
        {
            DisposeExplorerTakeover();
            AppLog.Write("explorer-takeover", "hook registration failed", ex);
            if (throwOnError) throw;
        }
    }

    private bool IsExplorerRequestCommitted(ExternalOpenRequest request) =>
        LeftPane.HasCommittedExternalOpen(request) || RightPane.HasCommittedExternalOpen(request);

    private void DisposeExplorerTakeover()
    {
        _explorerTakeover?.Dispose();
        _explorerTakeover = null;
    }

    private async Task<bool> TransferExplorerAsync(ExternalOpenRequest request, CancellationToken token)
    {
        if (!CanTakeOverExplorer()) return false;
        var pane = ActivePane;
        _externalOpenRunning = true;
        bool committed = false;
        try
        {
            ShowForExternalActivation();
            if (request.Path == "--recycle")
            {
                if (request.Selection.Length != 0 || !await pane.OpenRecycleBinAsync(request, token)) return false;
                token.ThrowIfCancellationRequested();
                committed = pane.HasCommittedExternalOpen(request);
                return committed;
            }
            if (!await pane.OpenLocationTabAsync(request.Path, external: request, cancellationToken: token)) return false;
            // A tab can be created long before its asynchronous directory read commits.
            while (!pane.HasCommittedExternalOpen(request))
            {
                if (_closing || _endingSession || !pane.HasExternalOpenTab(request) || pane.HasFailedExternalOpen(request)) return false;
                await Task.Delay(50, token);
            }
            token.ThrowIfCancellationRequested();
            AppLog.Write("explorer-takeover", $"id={request.Id} committed foreground={GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(this)}");
            committed = true;
            return true;
        }
        finally
        {
            try
            {
                if (!committed && request.Path != "--recycle" && NetworkLocation.IsNetwork(request.Path))
                    await pane.DiscardExternalOpenTabAsync(request);
            }
            finally { _externalOpenRunning = false; }
        }
    }
}
