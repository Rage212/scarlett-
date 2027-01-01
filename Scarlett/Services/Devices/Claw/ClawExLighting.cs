using HidSharp;
using System;
using System.Linq;

namespace Scarlett.Services.Devices
{
    internal sealed class ClawExLighting : IStickLighting
    {
        public bool Supported => AllyLighting.Supported;
        public void SetDark(bool dark) => AllyLighting.SetDark(dark);
        public string? UnsupportedReasonKey => null;
        public string? NoteKey => "LegionControllerExperimentalNote";
        public IControllerLights? Controller { get; } = new ClawExControllerLights();
    }

    internal sealed class ClawExControllerLights : IControllerLights
    {
        private (byte R,byte G,byte B,int Effect,int Brightness)? _last;
        private long _lastAt;
        public bool Supported => ClawExModel.Current;
        public bool IsOwnLampArray(string deviceId) => false; // use the verified vendor HID path only
        public StickLightingMode DefaultMode => StickLightingMode.Controller;
        public bool BrightnessDims(string? effect) => true;
        public void Forget() => _last = null;

        public void Send(StickLighting lighting, bool dark, string why, bool user)
        {
            lock (ClawExControllerMode.HidGate) SendLocked(lighting,dark,why,user);
        }

        private void SendLocked(StickLighting lighting, bool dark, string why, bool user)
        {
            if (!Supported || ClawExBridge.OtherControlRunning || ClawTweaksIntegration.BlocksNative) return;
            bool off = dark || StickLightingReports.IsOff(lighting);
            var c = StickLightingReports.ColourOf(lighting.Colour);
            var look = (c.R,c.G,c.B,StickLightingReports.EffectIndex(lighting.Effect),
                off ? 0 : StickLightingReports.LevelPercent[StickLightingReports.Level(lighting)]);
            if (!user && _last == look && Environment.TickCount64 - _lastAt < 3000) return;
            try
            {
                // Strict controller VID/PID, interface and output report filter. No other HID is touched.
                foreach (var device in DeviceList.Local.GetHidDevices(0x0DB0, 0x1901))
                {
                    if (!device.DevicePath.Contains("mi_01", StringComparison.OrdinalIgnoreCase)) continue;
                    if (device.GetMaxInputReportLength() != 64 || device.GetMaxOutputReportLength() != 64) continue;
                    var descriptor = device.GetReportDescriptor();
                    if (!descriptor.DeviceItems.SelectMany(i => i.Usages.GetAllValues()).Any(u => (u >> 16) == 0xFFA0)
                        || !descriptor.Reports.Any(r => r.ReportID == 0x0F)) continue;
                    if (!device.TryOpen(out var stream)) continue;
                    using (stream)
                    {
                        stream.ReadTimeout = 250;
                        stream.WriteTimeout = 500;
                        byte[] before = ReadBlock(stream);
                        byte[] next = BuildLighting(before, look.R, look.G, look.B, look.Item4, look.Item5);
                        // Read before writing; touch only the selected animation, not mappings, calibration or flash.
                        for (int at=0; at<221; at+=55)
                        {
                            int len = Math.Min(55,221-at);
                            if (before.AsSpan(at,len).SequenceEqual(next.AsSpan(at,len))) continue;
                            SendFrame(stream, 0x21, 586+at, len, next, at);
                        }
                        if (!ReadBlock(stream).SequenceEqual(next)) throw new InvalidOperationException("Lighting read-back differs");
                        _last=look; _lastAt=Environment.TickCount64;
                        DebugLogger.Log("[Claw EX] RGB lighting confirmed ("+why+")");
                        return;
                    }
                }
                DebugLogger.Log("[Claw EX] RGB vendor collection not found");
            }
            catch (Exception e) { DebugLogger.Log("[Claw EX] RGB: "+e.Message); }
        }

        // Protocol: 883-byte lighting slice at profile offset 586; 4 animations, 9 LED RGB triples per frame.
        // Facts from ClawConfigurator gate G4, only RAM opcode 0x21; 0x22 (flash save) is deliberately never sent.
        private static byte[] ReadBlock(HidStream stream)
        {
            byte[] result = new byte[883];
            for (int at=0; at<result.Length; at+=55)
            {
                int length=Math.Min(55,result.Length-at), offset=586+at;
                SendFrame(stream,0x04,offset,length,null,0);
                var until=Environment.TickCount64+1500;
                bool matched=false;
                while (Environment.TickCount64<until)
                {
                    byte[] frame=new byte[64];
                    int count;
                    try { count=stream.Read(frame,0,frame.Length); } catch (TimeoutException) { continue; }
                    if (count<9+length || frame[0]!=0x10 || frame[4]!=0x05
                        || frame[6]!=(byte)(offset>>8) || frame[7]!=(byte)offset || frame[8]!=(byte)length) continue;
                    Buffer.BlockCopy(frame,9,result,at,length); matched=true; break;
                }
                if (!matched) throw new TimeoutException("No matching MSI RGB response");
            }
            return result;
        }

        private static void SendFrame(HidStream stream, byte command, int offset, int length, byte[]? payload, int index)
        {
            var frame=new byte[64];
            frame[0]=0x0F; frame[3]=0x3C; frame[4]=command; frame[5]=0;
            frame[6]=(byte)(offset>>8); frame[7]=(byte)offset; frame[8]=(byte)length;
            if (payload!=null) Buffer.BlockCopy(payload,index,frame,9,length);
            stream.Write(frame,0,frame.Length);
        }

        internal static byte[] BuildLighting(byte[] current, byte r, byte g, byte b, int effect, int brightness)
        {
            if (current.Length!=883) throw new ArgumentException("Invalid lighting profile");
            var result=(byte[])current.Clone();
            result[0]=0; result[1]=(byte)(effect==0?1:effect==1?4:8);
            result[2]=9; result[3]=10; result[4]=(byte)Math.Clamp(brightness,0,100);
            (byte R,byte G,byte B)[] rainbow = { (255,0,0),(255,128,0),(255,255,0),(0,255,0),(0,255,255),(0,0,255),(128,0,255),(255,0,255) };
            for (int f=0;f<8;f++)
                for (int led=0;led<9;led++)
                {
                    var color=effect>=2?rainbow[(f+(effect==3?led:0))%8]:(r,g,b);
                    if (effect==1) 
                    {
                        int scale=(f%4) switch {0=>100,1=>50,2=>0,_=>50};
                        color=((byte)(r*scale/100),(byte)(g*scale/100),(byte)(b*scale/100));
                    }
                    int at=5+f*27+led*3;
                    result[at]=color.Item1; result[at+1]=color.Item2; result[at+2]=color.Item3;
                }
            return result;
        }
    }
}
