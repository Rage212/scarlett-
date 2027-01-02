using Scarlett.Services.Devices;
using Scarlett.Services;
using Scarlett.Models;
using Xunit;
using System;
using System.Linq;

namespace Scarlett.Tests
{
    public sealed class ClawExNativeRulesTests
    {
        [Fact]
        public void ClawStepsAndMappings()
        {
            Assert.Equal(new[]{10,15,20,25,30,35},ClawExNativeRules.Watts);
            Assert.Equal(15,ClawExNativeRules.Step(13,1));
            Assert.Equal(15,ClawExNativeRules.Step(17,-1));
            Assert.Equal(35,ClawExNativeRules.Step(35,1));
            Assert.Equal(0,ClawExNativeRules.Step(10,-1));
            Assert.True(ClawExNativeRules.WantsBar(DeviceFunction.Of("gamebar")));
            Assert.True(ClawExNativeRules.WantsBar(DeviceFunction.Keyboard(KeyCombo.Pack(0x47,win:true))));
            Assert.False(ClawExNativeRules.WantsBar(DeviceFunction.Of("quickmenu")));
            Assert.Equal(ClawExNativeRules.ButtonActions.Length,ClawExNativeRules.ButtonActions.Distinct().Count());
            Assert.Equal(0xad,ClawExNativeRules.Shortcut("mute"));
            Assert.Contains("endurance on",ClawExScript.Text);
            Assert.Contains("endurance off",ClawExScript.Text);
        }

        [Fact]
        public void CurveNeverDropsBelowFactoryOrFallsWithTemperature()
        {
            Assert.Equal(new[] {58,70,74,76,78,80,84},ClawExNativeRules.Fit(new[]{0,0,0,0,0,0,0}));
            Assert.Equal(Enumerable.Repeat(100,7).ToArray(),ClawExNativeRules.Fit(new[]{999,0,0,0,0,0,0}));
            Assert.Equal(new[]{58,70,74,90,90,90,90},ClawExNativeRules.With(ClawExNativeRules.Minimum,3,90));
            Assert.Contains("$minimum=@(58,70,74,76,78,80,84)",ClawExScript.Text);
            Assert.Contains("Unknown fan temperature table",ClawExScript.Text);
            Assert.Contains("Fan curve read-back differs",ClawExScript.Text);
        }
        [Fact]
        public void ModeReportsAreStrictAndDoNotWriteControllerProfiles()
        {
            var query=ClawExNativeRules.ModeReport(0x26);
            Assert.Equal(64,query.Length);
            Assert.Equal(new byte[]{0x0F,0,0,0x3C,0x26,0},query.Take(6));
            Assert.Equal(new byte[]{0x0F,0,0,0x3C,0x24,4},ClawExNativeRules.ModeReport(0x24,4).Take(6));
            Assert.Throws<ArgumentException>(()=>ClawExNativeRules.ModeReport(0x22));
            Assert.Throws<ArgumentException>(()=>ClawExNativeRules.ModeReport(0x24,255));
        }
        [Fact]
        public void BothButtonEventsAreIndependentAndUnknownEventsAreIgnored()
        {
            Assert.Equal(ClawFrontButton.MsiCenter,ClawExNativeRules.ButtonOf(0x220029));
            Assert.Equal(ClawFrontButton.QuickSettings,ClawExNativeRules.ButtonOf(0x220058));
            Assert.Equal(ClawFrontButton.QuickSettings,ClawExNativeRules.ButtonOf(0x58));
            Assert.Null(ClawExNativeRules.ButtonOf(0x22002A));
            Assert.Null(ClawExNativeRules.ButtonOf(0x220057));
            Assert.True(ClawExNativeRules.TryEvent("0x220058:180",out var button,out int age));
            Assert.Equal(ClawFrontButton.QuickSettings,button);
            Assert.Equal(180,age);
            Assert.False(ClawExNativeRules.TryEvent("0x22002A:50",out _,out _));
            Assert.False(ClawExNativeRules.TryEvent("0x220058:1501",out _,out _));
            Assert.False(ClawExNativeRules.TryEvent("0x220058:-1",out _,out _));
            Assert.False(ClawExNativeRules.TryEvent("0x220058:bad",out _,out _));
            Assert.Contains("MSI_Event",ClawExScript.Text);
            Assert.Contains("events=",ClawExScript.Text);
            Assert.Contains("Unregister-Event",ClawExScript.Text);
        }

        [Fact]
        public void SavedSingleDoubleAndCustomKeysRespectDefaults()
        {
            Assert.Equal("menu",ClawExNativeRules.Action(null));
            Assert.Equal("quickmenu",ClawExNativeRules.Action(null,quick:true));
            Assert.Equal("none",ClawExNativeRules.Action("invalid",true));
            Assert.Equal("gamebar",ClawExNativeRules.Action("gamebar"));
            Assert.Equal("library",ClawExNativeRules.Function(null,"library",false,false).Action);
            Assert.Equal("quickmenu",ClawExNativeRules.Function(null,null,false,true).Action);
            Assert.True(ClawExNativeRules.Function(null,null,true,true).IsNothing);
            var shortcut=new DeviceButtonFunction { Key=KeyCombo.Pack(0x47,ctrl:true,shift:true) };
            Assert.Equal(shortcut.Key,ClawExNativeRules.Function(shortcut,null,false,true).Key);
            Assert.Equal("none",ClawExNativeRules.Function(new DeviceButtonFunction { Action="none" },"menu",false,false).Action);
            Assert.Equal("menu",ClawExNativeRules.Function(new DeviceButtonFunction { Key=0x10000 },null,false,false).Action);
        }

        [Fact]
        public void EachButtonHasItsOwnDoublePressAndDebounceWindow()
        {
            var msi=new ClawClickGesture();
            var quick=new ClawClickGesture();
            Assert.Empty(msi.Press(1000,true));
            Assert.Empty(quick.Press(1050,true));
            Assert.Empty(msi.Press(1080,true)); // duplicate, not a second press
            Assert.Equal(new[]{true},msi.Press(1300,true));
            Assert.False(quick.Flush(1500));
            Assert.True(quick.Flush(1701)); // other button is independently a single
            Assert.False(msi.Flush(1800));
            Assert.Equal(new[]{false},quick.Press(2000,false)); // immediate when no double action
            Assert.Equal(new[]{false},msi.Press(2050,false));
        }

        [Fact]
        public void LateOrExpiredClicksDoNotBecomeDoubles()
        {
            var gesture=new ClawClickGesture();
            Assert.Empty(gesture.Press(1000,true));
            Assert.Equal(new[]{false},gesture.Press(1500,true));
            Assert.True(gesture.Flush(2151));
            Assert.Empty(gesture.Press(3000,true));
            Assert.False(gesture.Flush(5000)); // don't fire a stale pending press
            gesture.Reset();
            Assert.Equal(new[]{false},gesture.Press(5050,false));
        }
    }
}
