using Scarlett.Services;
using System.Linq;
using Xunit;
using Step = Scarlett.Services.SetupFlow.Step;

namespace Scarlett.Tests
{
    public sealed class SetupFlowTests
    {
        private static readonly SetupFlow.Facts AllyHandheld = new(
            LivingRoom: false, DeviceControl: true, HoldShortcuts: true, EnhancedSleep: true, Hibernate: true, SleepAnimation: true, EmulatedGames: true);

        [Fact]
        public void AnAllyHandheldGetsEveryPageInItsPlace() => Assert.Equal(new[]
        {
            Step.Device, Step.DeviceControl, Step.HoldShortcuts, Step.QuickResume, Step.EnhancedSleep, Step.Hibernate, Step.SleepAnimation,
            Step.Home, Step.Theme, Step.Pages, Step.SettingsLayout, Step.Updates, Step.SteamGridDb, Step.Accounts, Step.EmulatedGames, Step.Community,
        }, SetupFlow.Order(AllyHandheld));

        [Fact]
        public void EveryDeviceChoosesTheSettingsLayoutAfterTheOtherLookChoices()
        {
            var none = new SetupFlow.Facts(false, false, false, false, false, false, false);
            foreach (var facts in new[] { AllyHandheld, AllyHandheld with { LivingRoom = true }, none, none with { LivingRoom = true } })
            {
                var order = SetupFlow.Order(facts);
                Assert.Single(order, step => step == Step.SettingsLayout);
                Assert.Equal(order.IndexOf(Step.Pages) + 1, order.IndexOf(Step.SettingsLayout));
                Assert.Equal(order.IndexOf(Step.SettingsLayout) + 1, order.IndexOf(Step.Updates));
            }
        }

        [Fact]
        public void ALivingRoomPcGetsItsOwnPageInsteadOfDeviceControl()
        {
            var order = SetupFlow.Order(AllyHandheld with { LivingRoom = true });
            Assert.Equal(Step.LivingRoom, order[1]);
            Assert.DoesNotContain(Step.DeviceControl, order);
        }

        [Fact]
        public void NoPowerControlMeansNoDeviceControlPage() =>
            Assert.DoesNotContain(Step.DeviceControl, SetupFlow.Order(AllyHandheld with { DeviceControl = false }));

        [Fact]
        public void TheSleepAnimationOnlyComesWithEnhancedSleep()
        {
            Assert.DoesNotContain(Step.SleepAnimation, SetupFlow.Order(AllyHandheld with { EnhancedSleep = false }));
            Assert.DoesNotContain(Step.SleepAnimation, SetupFlow.Order(AllyHandheld with { SleepAnimation = false }));
        }

        [Fact]
        public void HibernateOnlyComesWithEnhancedSleepWhereThePcCanHibernate()
        {
            Assert.DoesNotContain(Step.Hibernate, SetupFlow.Order(AllyHandheld with { EnhancedSleep = false }));
            Assert.DoesNotContain(Step.Hibernate, SetupFlow.Order(AllyHandheld with { Hibernate = false }));
            var order = SetupFlow.Order(AllyHandheld);
            Assert.Equal(order.IndexOf(Step.EnhancedSleep) + 1, order.IndexOf(Step.Hibernate));
        }

        [Fact]
        public void TheDiscordInvitationIsAlwaysLast()
        {
            var none = new SetupFlow.Facts(false, false, false, false, false, false, false);
            Assert.Equal(Step.Community, SetupFlow.Order(none)[^1]);
            Assert.Equal(Step.Community, SetupFlow.Order(AllyHandheld)[^1]);
        }

        [Fact]
        public void ThePageOnScreenKeepsItsPlaceWhenItStopsBeingWanted()
        {
            var order = SetupFlow.Order(AllyHandheld with { EmulatedGames = false }, keep: Step.EmulatedGames);
            Assert.Equal(new[] { Step.Accounts, Step.EmulatedGames, Step.Community }, order.TakeLast(3));
            Assert.DoesNotContain(Step.EmulatedGames, SetupFlow.Order(AllyHandheld with { EmulatedGames = false }, keep: Step.Home));
        }

        [Fact]
        public void TheDevicePageCountsTheLongerWay()
        {
            var livingRoom = AllyHandheld with { LivingRoom = true, HoldShortcuts = false, EnhancedSleep = false };
            Assert.Equal(SetupFlow.Order(AllyHandheld).Count, SetupFlow.Remaining(Step.Device, AllyHandheld, livingRoom));
            Assert.Equal(SetupFlow.Order(AllyHandheld).Count, SetupFlow.Remaining(Step.Device, livingRoom, AllyHandheld));
            // A PC without power control: the living-room way has a page the handheld way doesn't.
            var pc = new SetupFlow.Facts(false, false, false, false, false, false, true);
            Assert.Equal(SetupFlow.Order(pc with { LivingRoom = true }).Count, SetupFlow.Remaining(Step.Device, pc, pc with { LivingRoom = true }));
        }

        [Fact]
        public void RemainingCountsTheCurrentPageAndWhatFollows()
        {
            Assert.Equal(1, SetupFlow.Remaining(Step.Community, AllyHandheld));
            Assert.Equal(3, SetupFlow.Remaining(Step.Accounts, AllyHandheld));
            Assert.Equal(2, SetupFlow.Remaining(Step.Accounts, AllyHandheld with { EmulatedGames = false }));
        }

        [Fact]
        public void AnsweringNeverAddsPages()
        {
            // Each fact turning false, as an answer or a finished search can make it, only ever takes pages away.
            var full = SetupFlow.Order(AllyHandheld);
            foreach (var fewer in new[]
            {
                AllyHandheld with { HoldShortcuts = false }, AllyHandheld with { EnhancedSleep = false }, AllyHandheld with { Hibernate = false },
                AllyHandheld with { SleepAnimation = false }, AllyHandheld with { EmulatedGames = false },
            })
                Assert.All(SetupFlow.Order(fewer), step => Assert.Contains(step, full));
        }
    }
}
