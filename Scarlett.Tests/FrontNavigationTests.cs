using Scarlett.Controls;
using System;
using System.Collections.Generic;
using Xunit;
using static Scarlett.Controls.FrontColumnKind;

namespace Scarlett.Tests
{
    public sealed class FrontNavigationTests
    {
        [Fact]
        public void StoreEveryTargetInEveryDirection() => Check(
            new[] { (Feature, 1), (Spots, 2), (Panel, 5) },
            // Each row gives the outcomes for left, right, up and down.
            ("F", "F", "S1", "search", "shelves"),
            ("S1", "F", "D1", "search", "S2"),
            ("S2", "F", "D4", "S1", "shelves"),
            ("All", "S1", "All", "search", "D1"),
            ("D1", "S1", "D1", "All", "D2"),
            ("D2", "S1", "D2", "D1", "D3"),
            ("D3", "S2", "D3", "D2", "D4"),
            ("D4", "S2", "D4", "D3", "shelves"));

        [Fact]
        public void GamePassEveryTargetInEveryDirection() => Check(
            new[] { (Feature, 1), (Panel, 5), (Panel, 5) },
            ("F", "F", "L1", "search", "shelves"),
            ("LAll", "F", "CAll", "search", "L1"),
            ("L1", "F", "C1", "LAll", "L2"),
            ("L2", "F", "C2", "L1", "L3"),
            ("L3", "F", "C3", "L2", "L4"),
            ("L4", "F", "C4", "L3", "shelves"),
            ("CAll", "LAll", "CAll", "search", "C1"),
            ("C1", "L1", "C1", "CAll", "C2"),
            ("C2", "L2", "C2", "C1", "C3"),
            ("C3", "L3", "C3", "C2", "C4"),
            ("C4", "L4", "C4", "C3", "shelves"));

        [Fact]
        public void FeatureSkipsACollapsedMiddleColumn() => Check(
            new[] { (Feature, 1), (Panel, 2) },
            ("F", "F", "C1", "search", "shelves"),
            ("CAll", "F", "CAll", "search", "C1"),
            ("C1", "F", "C1", "CAll", "shelves"));

        [Fact]
        public void SingleSpotUsesTheFullColumnHeight() => Check(
            new[] { (Feature, 1), (Spots, 1), (Panel, 3) },
            ("F", "F", "S", "search", "shelves"),
            ("S", "F", "D2", "search", "shelves"),
            ("All", "S", "All", "search", "D1"),
            ("D1", "S", "D1", "All", "D2"),
            ("D2", "S", "D2", "D1", "shelves"));

        [Fact]
        public void ShortPanelUsesTheNearestAvailableTarget() => Check(
            new[] { (Feature, 1), (Panel, 3), (Panel, 2) },
            ("F", "F", "L1", "search", "shelves"),
            ("LAll", "F", "CAll", "search", "L1"),
            ("L1", "F", "C1", "LAll", "L2"),
            ("L2", "F", "C1", "L1", "shelves"),
            ("CAll", "LAll", "CAll", "search", "C1"),
            ("C1", "L1", "C1", "CAll", "shelves"));

        [Fact]
        public void FeatureAloneHasBothVerticalExitsAndNeitherHorizontalExit() => Check(
            new[] { (Feature, 1) },
            ("F", "F", "F", "search", "shelves"));

        private static void Check((FrontColumnKind Kind, int Count)[] layout, params (string Target, string Left, string Right, string Up, string Down)[] cases)
        {
            var names = new Dictionary<FrontPosition, string>();
            int next = 0;
            for (int c = 0; c < layout.Length; c++)
                for (int i = 0; i < layout[c].Count; i++)
                    names.Add(new(c, i), cases[next++].Target);

            Assert.Equal(cases.Length, next);
            foreach (var (position, name) in names)
            {
                var test = Array.Find(cases, candidate => candidate.Target == name);
                Verify(FrontDirection.Left, test.Left);
                Verify(FrontDirection.Right, test.Right);
                Verify(FrontDirection.Up, test.Up);
                Verify(FrontDirection.Down, test.Down);

                void Verify(FrontDirection direction, string expected)
                {
                    var (destination, exit) = FrontNavigation.Move(layout, position, direction);
                    string actual = exit switch
                    {
                        FrontExit.Search => "search",
                        FrontExit.Shelves => "shelves",
                        _ => names[destination],
                    };
                    Assert.True(expected == actual, $"{name} {direction} went to {actual}; expected {expected}");
                }
            }
        }
    }
}
