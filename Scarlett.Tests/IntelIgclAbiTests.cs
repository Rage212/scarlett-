using System;
using System.Runtime.InteropServices;
using Scarlett.Services.Devices;
using Xunit;
using Abi = Scarlett.Services.Devices.IntelIgclAbi;

namespace Scarlett.Tests
{
    public class IntelIgclAbiTests
    {
        [Fact]
        public void X64LayoutsMatchControlLibrary()
        {
            if(IntPtr.Size!=8) return;
            Assert.Equal(36,Marshal.SizeOf<Abi.Init>());
            Assert.Equal(320,Marshal.SizeOf<Abi.Adapter>());
            Assert.Equal(64,Marshal.OffsetOf<Abi.Adapter>(nameof(Abi.Adapter.Vendor)).ToInt32());
            Assert.Equal(188,Marshal.OffsetOf<Abi.Adapter>(nameof(Abi.Adapter.Flags)).ToInt32());
            Assert.Equal(24,Marshal.SizeOf<Abi.Caps>());
            Assert.Equal(72,Marshal.SizeOf<Abi.Detail>());
            Assert.Equal(48,Marshal.OffsetOf<Abi.Detail>(nameof(Abi.Detail.PerApp)).ToInt32());
            Assert.Equal(56,Marshal.SizeOf<Abi.GetSet>());
            Assert.Equal(24,Marshal.OffsetOf<Abi.GetSet>(nameof(Abi.GetSet.AppLength)).ToInt32());
            Assert.Equal(32,Marshal.OffsetOf<Abi.GetSet>(nameof(Abi.GetSet.EnumValue)).ToInt32());
        }
        [Fact]
        public void FrameGenerationUsesIntelEnumNotMultiplier()
        {
            Assert.Equal(17u,Abi.FrameGeneration);
            Assert.Equal("Application default",Abi.Label(Abi.FrameGeneration,0));
            Assert.Equal("2×",Abi.Label(Abi.FrameGeneration,1));
            Assert.Equal("3×",Abi.Label(Abi.FrameGeneration,2));
            Assert.Equal("4×",Abi.Label(Abi.FrameGeneration,3));
            Assert.True(Abi.Supports(0b1011,3));
            Assert.False(Abi.Supports(0b1011,2));
            Assert.False(Abi.Supports(ulong.MaxValue,64));
        }
        [Theory]
        [InlineData("game.exe",true)]
        [InlineData("Game Shipping.EXE",true)]
        [InlineData("C:\\Games\\game.exe",false)]
        [InlineData("../game.exe",false)]
        [InlineData("game",false)]
        [InlineData(".exe",false)]
        [InlineData("gámé.exe",false)]
        [InlineData("a.exe ",false)]
        public void AcceptsOnlyUnambiguousDriverBasenames(string name,bool expected) =>
            Assert.Equal(expected,Abi.ValidExecutable(name));
    }
}
