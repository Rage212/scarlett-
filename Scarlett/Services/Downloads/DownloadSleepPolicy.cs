namespace Scarlett.Services.Downloads
{
    internal static class DownloadSleepPolicy
    {
        internal static bool CanMonitor(DownloadState state) =>
            state is DownloadState.Queued or DownloadState.Starting or DownloadState.Downloading
                or DownloadState.Installing or DownloadState.Done;
    }
}
