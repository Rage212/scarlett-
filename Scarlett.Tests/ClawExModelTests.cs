using Scarlett.Services.Devices;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class ClawExModelTests
    {
        [Theory]
        [InlineData("Micro-Star International Co., Ltd.","Claw 8 EX AI+ CG3EM","MS-1T91",true)]
        [InlineData("MSI","Claw 8 EX AI+ CG3EM-033UKY","",true)]
        [InlineData("MSI","Claw 8 EX AI+ CG3EM-034UKY","",true)]
        [InlineData("MSI","Claw 8 AI+ A2VM","MS-1T41",false)]
        [InlineData("MSI","Claw A1M","MS-1T41",false)]
        [InlineData("ASUS","Claw 8 EX AI+ CG3EM","MS-1T91",false)]
        [InlineData(null,null,null,false)]
        public void OnlyTheExIsRecognised(string? maker,string? product,string? board,bool expected)
            => Assert.Equal(expected,ClawExModel.Matches(maker,product,board));

        [Theory]
        [InlineData(0,0,8,10)]
        [InlineData(13,13,13,15)]
        [InlineData(17,30,17,30)]
        [InlineData(35,35,35,37)]
        [InlineData(99,99,35,45)]
        public void LimitsStayWithinMeasuredRange(int steady,int boost,int pl1,int pl2)
            => Assert.Equal((pl1,pl2),ClawExModel.Limits(steady,boost));
    }
}
