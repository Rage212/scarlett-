using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>When the mouse pointer is hidden over Scarlett's windows (PointerRules).</summary>
    public sealed class PointerRulesTests
    {
        private const long T = 1_000_000; // a TickCount64-like time well after boot

        [Fact]
        public void ShownAtStart()
        {
            Assert.False(new PointerRules().Hidden);
        }

        [Fact]
        public void ControllerHidesOnceAndMouseDoesNothingWhileShown()
        {
            var rules = new PointerRules();
            Assert.False(rules.MouseMoved(0, 0, T));
            Assert.False(rules.MouseButton(T));
            Assert.True(rules.Controller());
            Assert.True(rules.Hidden);
            Assert.False(rules.Controller()); // already hidden: nothing changes
        }

        [Fact]
        public void RealMouseMovementShowsOnlyAfterTravellingFromWhereItWasFirstSeen()
        {
            var rules = new PointerRules();
            rules.Controller();
            Assert.False(rules.MouseMoved(500, 300, T));       // a window appearing under the pointer: no movement yet
            Assert.False(rules.MouseMoved(500, 300, T + 10));  // the same place again
            Assert.False(rules.MouseMoved(502, 301, T + 20));  // jitter
            Assert.True(rules.MouseMoved(510, 300, T + 30));   // really moved
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void ControllerAfterMouseHidesAgainAndStartsOver()
        {
            var rules = new PointerRules();
            rules.Controller();
            rules.MouseMoved(0, 0, T);
            Assert.True(rules.MouseMoved(50, 0, T + 10));
            Assert.True(rules.Controller());
            // The old starting point is forgotten: the first move after hiding only sets a new one.
            Assert.False(rules.MouseMoved(50, 0, T + 20));
            Assert.True(rules.Hidden);
            Assert.True(rules.MouseMoved(200, 0, T + 30));
        }

        [Fact]
        public void MouseButtonShowsAtOnce()
        {
            var rules = new PointerRules();
            rules.Controller();
            Assert.True(rules.MouseButton(T));
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void GyroHidesAndItsOwnMovementNeverShows()
        {
            var rules = new PointerRules();
            Assert.True(rules.Gyro(T));
            // The last gyro movements landing over Scarlett's menu as it opens.
            Assert.False(rules.MouseMoved(900, 500, T + 5));
            Assert.False(rules.MouseMoved(960, 540, T + 50));
            Assert.False(rules.MouseButton(T + 100));
            Assert.False(rules.MouseMoved(1000, 560, T + PointerRules.GyroQuietMs - 1));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void MouseCountsAgainOnceGyroIsQuiet()
        {
            var rules = new PointerRules();
            rules.Gyro(T);
            long after = T + PointerRules.GyroQuietMs;
            Assert.False(rules.MouseMoved(1000, 560, after));    // where gyro left it: the starting point
            Assert.True(rules.MouseMoved(1020, 560, after + 16));
        }

        [Fact]
        public void MovementDuringGyroDoesNotCountTowardsShowing()
        {
            var rules = new PointerRules();
            rules.Controller();
            Assert.False(rules.MouseMoved(0, 0, T));            // starting point
            rules.GyroSeen(T + 10);                             // gyro moves the pointer far away
            Assert.False(rules.MouseMoved(400, 0, T + 20));
            long quiet = T + 10 + PointerRules.GyroQuietMs;
            Assert.False(rules.MouseMoved(400, 0, quiet));      // a new starting point where gyro left it
            Assert.False(rules.MouseMoved(403, 0, quiet + 10));
            Assert.True(rules.MouseMoved(400, 9, quiet + 20));
        }

        [Fact]
        public void GyroSeenAloneDoesNotHide()
        {
            var rules = new PointerRules();
            rules.GyroSeen(T);
            Assert.False(rules.Hidden);
        }

        [Fact]
        public void ScarlettsOwnParkingMoveIsIgnored()
        {
            var rules = new PointerRules();
            rules.Controller();
            rules.Parked(1919, 1079);
            Assert.True(rules.IsParkedAt(1919, 1079));
            Assert.False(rules.MouseMoved(1919, 1079, T));       // the move Scarlett's parking produced
            Assert.False(rules.MouseMoved(1919, 1079, T + 500)); // a window appearing over the parked pointer
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void RealMouseLeavingTheParkedCornerShowsAtOnce()
        {
            var rules = new PointerRules();
            rules.Controller();
            rules.Parked(1919, 1079);
            Assert.False(rules.MouseMoved(1915, 1077, T));      // less than the threshold from the corner
            Assert.True(rules.MouseMoved(1910, 1075, T + 10));  // the parked corner is the starting point: no extra move needed
            Assert.False(rules.Hidden);
            Assert.False(rules.IsParkedAt(1919, 1079));         // showing forgets the parked place
        }

        [Fact]
        public void ControllerPressAfterParkingKeepsTheCornerAsStartingPoint()
        {
            var rules = new PointerRules();
            rules.Controller();
            rules.Parked(0, 1079);
            Assert.False(rules.Controller());
            Assert.True(rules.MouseMoved(20, 1079, T));
        }

        [Fact]
        public void GyroMovingAParkedPointerForgetsTheCorner()
        {
            var rules = new PointerRules();
            rules.Controller();
            rules.Parked(1919, 1079);
            rules.GyroSeen(T);
            Assert.False(rules.MouseMoved(900, 500, T + 5));    // gyro's movement
            Assert.False(rules.IsParkedAt(1919, 1079));
            long quiet = T + PointerRules.GyroQuietMs;
            Assert.False(rules.MouseMoved(900, 500, quiet));    // where gyro left it: the starting point
            Assert.True(rules.MouseMoved(920, 500, quiet + 10));
        }

        [Fact]
        public void ComingToTheFrontAfterGyroHidesEvenWhenAMouseHadShownIt()
        {
            var rules = new PointerRules();
            rules.Controller();
            Assert.True(rules.MouseButton(T));                   // a mouse before the game
            Assert.False(rules.Hidden);
            rules.GyroSeen(T + 10_000);                          // gyro aiming in the game (gyro thread: only a time)
            Assert.True(rules.CameToFront(T + 10_000));
            Assert.True(rules.Hidden);
            Assert.False(rules.CameToFront(T + 10_000));         // already hidden: nothing changes
        }

        [Fact]
        public void ComingToTheFrontWithoutGyroLeavesAMouseUsersPointer()
        {
            var rules = new PointerRules();
            rules.Controller();
            Assert.True(rules.MouseButton(T + 1000));
            Assert.False(rules.CameToFront(long.MinValue));      // no gyro at all
            Assert.False(rules.Hidden);

            var gyroFirst = new PointerRules();
            gyroFirst.Gyro(T);
            long quiet = T + PointerRules.GyroQuietMs;
            Assert.True(gyroFirst.MouseButton(quiet));           // the mouse came after the gyro movement
            Assert.False(gyroFirst.CameToFront(T));
            Assert.False(gyroFirst.Hidden);
        }

        [Fact]
        public void ComingToTheFrontAfterGyroFromTheStartHides()
        {
            var rules = new PointerRules();
            Assert.True(rules.CameToFront(T));
            Assert.True(rules.Hidden);
        }

        [Fact]
        public void ParksBottomRightOnASingleMonitor()
        {
            Assert.Equal((1919, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, OnMonitors((0, 0, 1920, 1080))));
        }

        [Fact]
        public void ParksBottomLeftWhenATvIsToTheRight()
        {
            var monitors = OnMonitors((0, 0, 1920, 1080), (1920, 0, 5760, 2160));
            Assert.Equal((0, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksTopRightWhenBothBottomCornersBorderAnotherMonitor()
        {
            var monitors = OnMonitors((0, 0, 1920, 1080), (-500, 1080, 2500, 2160));
            Assert.Equal((1919, 0), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksBottomRightAnywayWhenEveryCornerBordersAnotherMonitor()
        {
            var monitors = OnMonitors((-3000, -3000, 6000, 6000));
            Assert.Equal((1919, 1079), PointerRules.ParkingSpot(0, 0, 1920, 1080, monitors));
        }

        [Fact]
        public void ParksOnASecondMonitorsOwnCorner()
        {
            var monitors = OnMonitors((0, 0, 1920, 1080), (1920, 0, 4480, 1440));
            Assert.Equal((4479, 1439), PointerRules.ParkingSpot(1920, 0, 4480, 1440, monitors));
        }

        private static System.Func<int, int, bool> OnMonitors(params (int Left, int Top, int Right, int Bottom)[] monitors) =>
            (x, y) =>
            {
                foreach (var m in monitors)
                    if (x >= m.Left && x < m.Right && y >= m.Top && y < m.Bottom) return true;
                return false;
            };

        [Fact]
        public void AnOlderGyroTimeDoesNotShortenTheQuietTime()
        {
            var rules = new PointerRules();
            rules.Gyro(T + 100);
            rules.GyroSeen(T);
            Assert.False(rules.MouseButton(T + 100 + PointerRules.GyroQuietMs - 1));
            Assert.True(rules.MouseButton(T + 100 + PointerRules.GyroQuietMs));
        }
    }
}
