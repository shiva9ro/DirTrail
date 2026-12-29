using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace DirTrail
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        private Window? _window;
        private Microsoft.Windows.AppLifecycle.AppInstance? _instance;
        private readonly Queue<Services.ExternalOpenRequest?> _pendingActivations = new();

        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            StartupTiming.Mark("app.constructor.begin");
            UnhandledException += (_, args) => Services.AppLog.Checkpoint("crash WinUI unhandled", args.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Services.AppLog.Checkpoint($"crash CLR terminating={args.IsTerminating}", args.ExceptionObject as Exception);
            InitializeComponent();
            StartupTiming.Mark("app.constructor.end");
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            StartupTiming.Mark("launch.begin");
            var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
            (Services.ExternalOpenRequest? request, string? dataDirectory) launch;
            try
            {
                launch = Services.ActivationPath.Read(activation, startup: true);
                Services.AppDataPaths.Initialize(launch.dataDirectory);
                StartupTiming.Mark("launch.arguments-ready");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DirTrail startup arguments failed: {ex}");
                Environment.ExitCode = 2;
                Exit();
                return;
            }
            string key = "DirTrail.MainWindow";
            if (launch.dataDirectory is { } directory)
                key += "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(directory.ToUpperInvariant())));
            _instance = Microsoft.Windows.AppLifecycle.AppInstance.FindOrRegisterForKey(key);
            StartupTiming.Mark("launch.instance-registered");
            if (!_instance.IsCurrent)
            {
                try { await _instance.RedirectActivationToAsync(activation); }
                catch (Exception ex) { Services.AppLog.Write("activation", "redirect failed", ex); }
                Exit();
                return;
            }
            var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            _instance.Activated += (_, incoming) =>
            {
                try
                {
                    // Materialize the request before returning from the activation callback.
                    // The sender may exit before the UI dispatcher processes the queued work.
                    var path = Services.ActivationPath.Read(incoming).Request;
                    if (!dispatcher.TryEnqueue(() =>
                    {
                        try
                        {
                            if (_window is MainWindow existing) existing.QueueExternalRequest(path);
                            else _pendingActivations.Enqueue(path);
                        }
                        catch (Exception ex) { Services.AppLog.Write("activation", "dispatch failed", ex); }
                    })) Services.AppLog.Write("activation", "dispatch rejected");
                }
                catch (Exception ex) { Services.AppLog.Write("activation", "receive failed", ex); }
            };
            StartupTiming.Mark("launch.settings.begin");
            var startup = await new Services.AppPreferencesStore(
                System.IO.Path.Combine(Services.AppDataPaths.DirectoryPath, "settings.json")).LoadForStartupAsync();
            StartupTiming.Mark("launch.settings.end");
            var leftRead = Services.StartupDirectoryRead.Start(startup.Preferences.StartPath(true));
            var rightRead = Services.StartupDirectoryRead.Start(startup.Preferences.StartPath(false));
            StartupTiming.Mark("launch.prefetch.dispatched");
            StartupTiming.Mark("launch.localization.begin");
            if (startup.LanguageError is { } languageError)
                Services.AppLog.Write("localization", "Language preference could not be read: " + languageError.Message);
            Services.UiText.Initialize(startup.LanguagePreference);
            StartupTiming.Mark("launch.localization.end");
            var mainWindow = new MainWindow();
            _window = mainWindow;
            mainWindow.PrepareLaunch(startup, leftRead, rightRead);
            StartupTiming.Mark("launch.activate.begin");
            _window.Activate();
            StartupTiming.Mark("launch.activate.end");
            mainWindow.QueueExternalRequest(launch.request);
            while (_pendingActivations.Count > 0) mainWindow.QueueExternalRequest(_pendingActivations.Dequeue());
            StartupTiming.Mark("launch.requests-queued");
            StartupTiming.CompleteLaunch();
        }
    }

    // Startup callbacks run on the UI thread. Keep phase boundaries in memory so
    // logging and process inspection do not add work to the measured intervals.
    internal static class StartupTiming
    {
        private static readonly long Origin = System.Diagnostics.Stopwatch.GetTimestamp();
        private static readonly DateTimeOffset OriginUtc = DateTimeOffset.UtcNow;
        private static readonly List<(string Phase, double Ms)> Phases = new(48);
        private static bool _launchComplete, _uiComplete, _uiReady, _written;

        [System.Runtime.CompilerServices.ModuleInitializer]
        internal static void MarkManagedModuleInitialization() => Mark("managed.module-initializer");

        internal static void Mark(string phase)
        {
            if (_written) return;
            Phases.Add((phase, System.Diagnostics.Stopwatch.GetElapsedTime(Origin).TotalMilliseconds));
        }

        internal static void CompleteLaunch()
        {
            _launchComplete = true;
            TryWrite();
        }

        internal static void CompleteUi(bool ready)
        {
            _uiReady = ready;
            _uiComplete = true;
            TryWrite();
        }

        private static void TryWrite()
        {
            if (_written || !_launchComplete || !_uiComplete) return;
            _written = true;
            try
            {
                string processToOrigin = "unknown";
                try
                {
                    using var process = System.Diagnostics.Process.GetCurrentProcess();
                    processToOrigin = FormattableString.Invariant($"{(OriginUtc - process.StartTime.ToUniversalTime()).TotalMilliseconds:F1}");
                }
                catch { /* The monotonic phase measurements are still valid. */ }
                string phases = string.Join(",", Phases.Select(p => FormattableString.Invariant($"{p.Phase}:{p.Ms:F1}")));
                Services.AppLog.Write("startup-timing", FormattableString.Invariant(
                    $"result={(_uiReady ? "ready" : "incomplete")} originUtc={OriginUtc:O} processToOriginMs={processToOrigin} phases={phases}"));
            }
            catch { /* Diagnostics must not interrupt startup. */ }
            finally { Phases.Clear(); }
        }
    }
}
