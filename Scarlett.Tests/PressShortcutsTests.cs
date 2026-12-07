using Scarlett.Services;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    public class PressShortcutsTests
    {
        private const byte ArmouryCrate = 56, Library = 147, CommandCenter = 166;

        private static Dictionary<string, string> Saved(string slot, string action) => new() { [slot] = action };

        [Fact]
        public void NothingSavedMeansEveryPressDoesWhatItAlwaysDid()
        {
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(Library, null));
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(ArmouryCrate, null));
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(CommandCenter, null));
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(Library, new Dictionary<string, string>()));
        }

        [Fact]
        public void ArmouryCrateAndLibraryReadTheSameSlot()
        {
            var saved = Saved(HoldShortcuts.LibrarySlot, "screenshot");
            Assert.Equal("screenshot", PressShortcuts.ActionForButton(ArmouryCrate, saved));
            Assert.Equal("screenshot", PressShortcuts.ActionForButton(Library, saved));
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(CommandCenter, saved));
        }

        [Fact]
        public void NothingIsAChoiceOfItsOwn()
        {
            var saved = Saved(HoldShortcuts.CommandCenterSlot, HoldShortcuts.Nothing);
            Assert.Equal(HoldShortcuts.Nothing, PressShortcuts.ActionForButton(CommandCenter, saved));
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(Library, saved));
        }

        [Fact]
        public void AnUnknownSavedValueFallsBackToTheDefault()
        {
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(Library, Saved(HoldShortcuts.LibrarySlot, "launch-rockets")));
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(CommandCenter, Saved(HoldShortcuts.CommandCenterSlot, "")));
        }

        [Fact]
        public void OtherButtonsKeepTheirPress()
        {
            var saved = Saved(HoldShortcuts.LibrarySlot, "taskview");
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(165, saved));
            Assert.Equal(PressShortcuts.Default, PressShortcuts.ActionForButton(0, saved));
        }

        [Fact]
        public void OnlyChangedSlotsAreSaved()
        {
            var saved = PressShortcuts.With(null, HoldShortcuts.CommandCenterSlot, "record");
            Assert.Equal(Saved(HoldShortcuts.CommandCenterSlot, "record"), saved);
            Assert.Null(PressShortcuts.With(saved, HoldShortcuts.CommandCenterSlot, PressShortcuts.Default));
            // An unknown value left in the file is dropped once another slot changes.
            Assert.Equal(Saved(HoldShortcuts.LibrarySlot, "none"),
                PressShortcuts.With(Saved(HoldShortcuts.CommandCenterSlot, "bogus"), HoldShortcuts.LibrarySlot, "none"));
        }

        [Fact]
        public void WithLeavesTheSavedMapAlone()
        {
            var saved = Saved(HoldShortcuts.LibrarySlot, "gamebar");
            var next = PressShortcuts.With(saved, HoldShortcuts.CommandCenterSlot, "keyboard");
            Assert.Equal(Saved(HoldShortcuts.LibrarySlot, "gamebar"), saved);
            Assert.Equal(new Dictionary<string, string> { [HoldShortcuts.LibrarySlot] = "gamebar", [HoldShortcuts.CommandCenterSlot] = "keyboard" }, next);
        }

        [Fact]
        public void TheDefaultComesFirstAndEveryHoldActionIsOffered()
        {
            Assert.Equal(PressShortcuts.Default, PressShortcuts.Actions[0]);
            foreach (var action in HoldShortcuts.Actions) Assert.Contains(action, PressShortcuts.Actions);
        }
    }
}
