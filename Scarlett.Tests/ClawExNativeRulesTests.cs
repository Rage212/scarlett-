using Scarlett.Services.Devices;
using Xunit;
using System;
using System.Linq;

namespace Scarlett.Tests
{
    public sealed class ClawExNativeRulesTests
    {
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
        public void ButtonActionDefaultsAndEventGateAreConservative()
        {
            Assert.Equal("menu",ClawExNativeRules.Action(null));
            Assert.Equal("none",ClawExNativeRules.Action("invalid",true));
            Assert.Equal("gamebar",ClawExNativeRules.Action("gamebar"));
            Assert.Contains("MSI_Event",ClawExScript.Text);
            Assert.Contains("0x220029",ClawExScript.Text);
            Assert.Contains("Unregister-Event",ClawExScript.Text);
        }
    }
}
