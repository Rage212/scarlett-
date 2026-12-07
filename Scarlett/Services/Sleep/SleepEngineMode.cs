namespace Scarlett.Services.Sleep
{
    // Snapshot at process startup: only one engine may own a running session.
    internal static class SleepEngineMode
    {
        internal static readonly bool Upstream = SettingsStore.Data.UpstreamSleepEngine;
    }
}
