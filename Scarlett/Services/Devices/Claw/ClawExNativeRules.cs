using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Services.Devices
{
    // Pure model rules; the same minimums are independently enforced by the privileged helper.
    internal static class ClawExNativeRules
    {
        internal static readonly int[] Temperatures = { 40, 47, 50, 57, 64, 71, 78 };
        internal static readonly int[] Minimum = { 58, 70, 74, 76, 78, 80, 84 };
        internal static readonly string[] ButtonActions = { "menu", "library", "gamebar", "screenshot", "none" };
        internal static string Action(string? value, bool twice = false) => ButtonActions.Contains(value) ? value! : twice ? "none" : "menu";
        internal static int[] Fit(IReadOnlyList<int>? values)
        {
            var result = (int[])Minimum.Clone();
            if (values?.Count != Minimum.Length) return result;
            for (int i=0;i<result.Length;i++)
                result[i]=Math.Max(i==0?0:result[i-1],Math.Clamp(values[i], Minimum[i], 100));
            return result;
        }
        internal static int[] With(IReadOnlyList<int> values, int index, int speed)
        {
            var result=Fit(values);
            speed=Math.Clamp(speed,Minimum[index],100);
            for(int i=0;i<result.Length;i++)
                result[i]=i<index?Math.Min(result[i],speed):i>index?Math.Max(result[i],speed):speed;
            return Fit(result);
        }
        internal static bool IsMode(byte mode) => mode is 1 or 2 or 4;
        internal static byte[] ModeReport(byte opcode, byte mode=0)
        {
            if (opcode!=0x26 && (opcode!=0x24 || !IsMode(mode))) throw new ArgumentException("Unknown controller mode command");
            byte[] frame=new byte[64];
            frame[0]=0x0F; frame[3]=0x3C; frame[4]=opcode; frame[5]=mode;
            return frame;
        }
    }
}
