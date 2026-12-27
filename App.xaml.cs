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
            UnhandledException += (_, args) => Services.AppLog.Checkpoint("crash WinUI unhandled", args.Exception);
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                Services.AppLog.Checkpoint($"crash CLR terminating={args.IsTerminating}", args.ExceptionObject as Exception);
            InitializeComponent();
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override async void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
            (Services.ExternalOpenRequest? request, string? dataDirectory) launch;
            try
            {
                launch = Services.ActivationPath.Read(activation, startup: true);
                Services.AppDataPaths.Initialize(launch.dataDirectory);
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
            await Services.UiText.InitializeAsync();
            var mainWindow = new MainWindow();
            _window = mainWindow;
            await mainWindow.PrepareLaunchAsync();
            _window.Activate();
            mainWindow.QueueExternalRequest(launch.request);
            while (_pendingActivations.Count > 0) mainWindow.QueueExternalRequest(_pendingActivations.Dequeue());
        }
    }
}
