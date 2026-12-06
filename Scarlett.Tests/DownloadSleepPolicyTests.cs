using Scarlett.Services.Downloads;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class DownloadSleepPolicyTests
    {
        [Theory]
        [InlineData(DownloadState.Queued, true)]
        [InlineData(DownloadState.Starting, true)]
        [InlineData(DownloadState.Downloading, true)]
        [InlineData(DownloadState.Installing, true)]
        [InlineData(DownloadState.Done, true)]
        [InlineData(DownloadState.WaitingForGame, false)]
        [InlineData(DownloadState.Paused, false)]
        [InlineData(DownloadState.Failed, false)]
        [InlineData(DownloadState.Canceled, false)]
        public void OnlyRunnableOrCompletedJobsCanKeepTheModeActive(DownloadState state, bool canMonitor) =>
            Assert.Equal(canMonitor, DownloadSleepPolicy.CanMonitor(state));
    }
}
