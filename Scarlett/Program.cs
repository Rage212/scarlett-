using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using Scarlett.Models;
using Scarlett.Services;
using System;
using System.Threading;
using Windows.ApplicationModel.Activation;

namespace Scarlett
{
    /// <summary>
    /// Entry point. Keeps Scarlett to a single instance: a second launch (Game Bar's Home or Library
    /// button, a scarlett:// link, Windows relaunching the home app) is handed to the running instance.
    /// </summary>
    public static class Program
    {
        private const string InstanceKey = "ScarlettStudioPreview";

        [STAThread]
        public static int Main(string[] args)
        {
            // The power button daemon is this executable with a flag: no WinUI, no single-instance key.
            if (Services.Sleep.PowerButtonDaemon.IsDaemonLaunch(args)) return Services.Sleep.PowerButtonDaemon.Run(args);
            WinRT.ComWrappersSupport.InitializeComWrappers();
            AppLanguage.Capture();
            DevPreview.Load();

            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            if (activation.Kind == ExtendedActivationKind.StartupTask && !DeviceProfile.IsLivingRoom) return 0;
            var request = Request.From(activation);
            DebugLogger.Log($"=== Start: {activation.Kind}, tab={request.Tab ?? "-"}, link={request.FromLink} ===");

            var primary = AppInstance.FindOrRegisterForKey(InstanceKey);
            if (!primary.IsCurrent)
            {
                try
                {
                    // Never wait forever: if the running instance is shutting down, the redirect never completes.
                    if (!primary.RedirectActivationToAsync(activation).AsTask().Wait(TimeSpan.FromSeconds(5)))
                        DebugLogger.Log("Redirect to the running instance timed out");
                }
                catch (Exception ex)
                {
                    DebugLogger.Log($"Redirect to the running instance failed: {ex.Message}");
                }
                Environment.Exit(0);
            }

            primary.Activated += (_, redirected) =>
            {
                var r = Request.From(redirected);
                DebugLogger.Log($"Redirected: {redirected.Kind}, tab={r.Tab ?? "-"}, link={r.FromLink}");
                if (r.FromLink) App.ShowFromLink();
                else App.ShowTabFromRedirect(r.Tab ?? "home");
            };

            App.StartTab = request.Tab;
            Microsoft.UI.Xaml.Application.Start(startup =>
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                new App(openedFromLink: request.FromLink);
            });

            Environment.Exit(0);
            return 0;
        }

        /// <summary>What a launch asks for: a tab to open, and whether it came from a scarlett:// link.</summary>
        private readonly record struct Request(string? Tab, bool FromLink)
        {
            public static Request From(AppActivationArguments activation)
            {
                if (activation.Kind != ExtendedActivationKind.Protocol || activation.Data is not IProtocolActivatedEventArgs protocol)
                    return default;

                var uri = protocol.Uri;
                if (uri.Scheme.Equals("scarlett-studio", StringComparison.OrdinalIgnoreCase))
                    return new Request(null, FromLink: true);

                // Game Bar's Home and Library buttons.
                if (uri.Scheme.Equals("windows.gaming", StringComparison.OrdinalIgnoreCase))
                {
                    string page = uri.AbsolutePath.Trim('/').ToLowerInvariant();
                    if (page is "home" or "library") return new Request(page, false);
                }

                DebugLogger.Log($"Unhandled launch link: {uri}");
                return default;
            }
        }
    }
}
