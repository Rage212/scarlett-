using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class KeyComboTests
    {
        private static string? Names(int vk) => vk switch
        {
            0x48 => "H", 0x09 => "Tab", 0xA0 => "Left Shift", 0xA2 => "Left Ctrl", _ => null,
        };

        [Fact]
        public void PacksAndUnpacksModifiers()
        {
            int value = KeyCombo.Pack(0x48, ctrl: true, shift: true);
            Assert.Equal(0x348, value);
            Assert.Equal(0x48, KeyCombo.Key(value));
            Assert.Equal(KeyCombo.Ctrl | KeyCombo.Shift, KeyCombo.ModifiersOf(value));
            Assert.True(KeyCombo.HasCtrl(value));
            Assert.True(KeyCombo.HasShift(value));
            Assert.False(KeyCombo.HasAlt(value));
            Assert.False(KeyCombo.HasWin(value));
            Assert.True(KeyCombo.IsCombo(value));
            Assert.Equal(value, KeyCombo.Pack(0x48, KeyCombo.Ctrl | KeyCombo.Shift));
        }

        [Fact]
        public void OldSingleKeyValuesStayOneKey()
        {
            Assert.False(KeyCombo.IsCombo(0x48));
            Assert.Equal(0x48, KeyCombo.Key(0x48));
            Assert.Equal(0, KeyCombo.ModifiersOf(0x48));
            Assert.Equal(new ushort[] { 0x48 }, KeyCombo.Keys(0x48));
            Assert.Equal(0x48, KeyCombo.Pack(0x48));
        }

        [Fact]
        public void UnmappedHasNoKeys()
        {
            Assert.False(KeyCombo.IsCombo(0));
            Assert.Empty(KeyCombo.Keys(0));
            Assert.Equal(0, KeyCombo.Pack(0, KeyCombo.Ctrl));
        }

        [Fact]
        public void ALoneModifierKeyStaysASingleKey()
        {
            Assert.False(KeyCombo.IsCombo(0xA0));
            Assert.Equal(new ushort[] { 0xA0 }, KeyCombo.Keys(0xA0));
            // Shift held with (right) Shift is still just that Shift.
            Assert.Equal(0xA1, KeyCombo.Pack(0xA1, KeyCombo.Shift));
            Assert.Equal(0x5B, KeyCombo.Pack(0x5B, win: true));
            // Another modifier held with it makes a combination.
            Assert.True(KeyCombo.IsCombo(KeyCombo.Pack(0xA0, ctrl: true)));
        }

        [Fact]
        public void PressesModifiersFirstInAFixedOrder()
        {
            int value = KeyCombo.Pack(0x48, ctrl: true, shift: true, alt: true, win: true);
            Assert.Equal(new ushort[] { 0xA2, 0xA0, 0xA4, 0x5B, 0x48 }, KeyCombo.Keys(value));
            Assert.Equal(new ushort[] { 0x5B, 0x09 }, KeyCombo.Keys(KeyCombo.Pack(0x09, win: true)));
        }

        [Fact]
        public void NamesCombinations()
        {
            Assert.Equal("Ctrl + Shift + H", KeyCombo.Name(KeyCombo.Pack(0x48, ctrl: true, shift: true), Names));
            Assert.Equal("Win + Tab", KeyCombo.Name(KeyCombo.Pack(0x09, win: true), Names));
            Assert.Equal("H", KeyCombo.Name(0x48, Names));
            Assert.Equal("Left Shift", KeyCombo.Name(0xA0, Names));
            Assert.Equal("Ctrl + Left Shift", KeyCombo.Name(KeyCombo.Pack(0xA0, ctrl: true), Names));
            Assert.Equal("Alt + Key 0x7E", KeyCombo.Name(KeyCombo.Pack(0x7E, alt: true), Names));
        }

        [Fact]
        public void FlagsBothSidesOfAModifier()
        {
            Assert.Equal(KeyCombo.Ctrl, KeyCombo.FlagOf(0xA2));
            Assert.Equal(KeyCombo.Ctrl, KeyCombo.FlagOf(0xA3));
            Assert.Equal(KeyCombo.Alt, KeyCombo.FlagOf(0xA5));
            Assert.Equal(KeyCombo.Win, KeyCombo.FlagOf(0x5B));
            Assert.Null(KeyCombo.FlagOf(0x48));
        }
    }
}
