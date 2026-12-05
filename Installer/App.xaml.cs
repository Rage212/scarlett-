using System;
using System.Windows;
using System.Windows.Threading;

namespace ScarlettSetup
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            DispatcherUnhandledException += OnCrash;
            base.OnStartup(e);

            if (e.Args.Length == 5 && e.Args[0] == Setup.ElevatedArgument)
            {
                Shutdown(Setup.RunElevatedHelper(e.Args));
                return;
            }
            bool update = e.Args.Length == 1 && e.Args[0] == "--update";
            int launcherPid = 0;
            string handoff = null;
            if (e.Args.Length == 3 && e.Args[0] == "--update")
            {
                if (!int.TryParse(e.Args[1], out launcherPid) || launcherPid <= 0 ||
                    !Guid.TryParseExact(e.Args[2], "N", out _))
                {
                    Shutdown(2);
                    return;
                }
                handoff = e.Args[2];
                update = true;
            }

            MainWindow = new MainWindow(update, launcherPid, handoff);
            MainWindow.Show();
        }

        private static void OnCrash(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Setup.Log("CRASH: " + e.Exception);
            MessageBox.Show("Scarlett Setup ran into a problem and has to close.\n\n" + e.Exception.Message + "\n\nDetails: " + Setup.LogPath,
                "Scarlett Setup", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
            Current.Shutdown(1);
        }
    }
}
