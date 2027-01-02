using Scarlett.Theming;
using Scarlett.Models;
using Xunit;

namespace Scarlett.Tests
{
    public class GlassTintTests
    {
        [Fact]
        public void DefaultPreservesAppearanceAndSavedValuesAreBounded()
        {
            var data = new ScarlettSettingsData();
            Assert.Equal(50, data.GlassTransparency);
            Assert.Equal(100, GlassTint.Alpha(data.GlassTransparency,100));
            Assert.Equal(45, GlassTint.Step(50,-1));
            Assert.Equal(100, GlassTint.Step(100,1));
            data.GlassTransparency = -20;
            Assert.Equal(0, data.GlassTransparency);
            data.GlassTransparency = 120;
            Assert.Equal(100, data.GlassTransparency);
        }

        [Theory]
        [InlineData(100)]
        [InlineData(105)]
        [InlineData(152)]
        public void BrighterBackgroundKeepsContrast(int tint)
        {
            Assert.Equal(255,GlassTint.Alpha(0,tint));
            Assert.Equal(tint,GlassTint.Alpha(50,tint));
            for(int i=0;i<100;i++)
                Assert.True(GlassTint.Alpha(i,tint)>=GlassTint.Alpha(i+1,tint));
            Assert.InRange(GlassTint.Alpha(100,tint),1,tint-1);
        }
    }
}
