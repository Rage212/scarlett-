using HidSharp;
using Scarlett.Services.Power;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    // Only the documented EX vendor collection. Query first, change only on explicit request, query again.
    internal static class ClawExControllerMode
    {
        internal static readonly object HidGate=new();
        internal static string ModeName(byte? mode) => mode switch {1=>"Gamepad (XInput)",2=>"Gamepad (DirectInput)",4=>"Desktop / mouse",_=>"Not detected"};
        internal static async Task<byte?> ReadAsync() => await Task.Run(() => ReadOrSet(null));
        internal static async Task<bool> SetAsync(byte mode) => await Task.Run(() => ReadOrSet(mode)==mode);
        private static byte? ReadOrSet(byte? wanted)
        {
            lock(HidGate)
            {
                if (!ClawExModel.Current || !PowerService.ScarlettControl || !ClawExBridge.Ready ||
                    ClawExBridge.OtherControlRunning || ClawTweaksIntegration.BlocksNative) return null;
                if (wanted!=null && !ClawExNativeRules.IsMode(wanted.Value)) return null;
                try
                {
                    foreach(var dev in DeviceList.Local.GetHidDevices(0x0DB0,0x1901))
                    {
                        if (!dev.DevicePath.Contains("mi_01",StringComparison.OrdinalIgnoreCase) ||
                            dev.GetMaxInputReportLength()!=64 || dev.GetMaxOutputReportLength()!=64) continue;
                        var desc=dev.GetReportDescriptor();
                        if (!desc.DeviceItems.SelectMany(i=>i.Usages.GetAllValues()).Any(u=>(u>>16)==0xFFA0) ||
                            !desc.Reports.Any(r=>r.ReportID==0x0F) || !dev.TryOpen(out var stream)) continue;
                        using(stream)
                        {
                            stream.ReadTimeout=250; stream.WriteTimeout=500;
                            byte? before=Query(stream);
                            if (before==null) continue;
                            if (wanted==null || before==wanted) return before;
                            byte[] output=ClawExNativeRules.ModeReport(0x24,wanted.Value);
                            stream.Write(output,0,output.Length);
                            // The vendor mode switch is not acknowledged by itself; query the live mode.
                            System.Threading.Thread.Sleep(150);
                            return Query(stream);
                        }
                    }
                }
                catch(Exception ex) { DebugLogger.Log("[Claw EX] controller mode: "+ex.Message); }
                return null;
            }
        }
        private static byte? Query(HidStream stream)
        {
            byte[] output=ClawExNativeRules.ModeReport(0x26);
            stream.Write(output,0,output.Length);
            long end=Environment.TickCount64+2000;
            while(Environment.TickCount64<end)
            {
                byte[] data=new byte[64];
                int n;
                try { n=stream.Read(data,0,data.Length); } catch(TimeoutException) { continue; }
                if(n>=6 && data[0]==0x10 && data[4]==0x27 && ClawExNativeRules.IsMode(data[5])) return data[5];
            }
            return null;
        }
    }
}
