using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Scarlett.Models;

namespace Scarlett.Services.Devices
{
    // These are two WMI button click notifications, not down/up state.
    internal enum ClawFrontButton { MsiCenter, QuickSettings }

    // Pure model rules; the same minimums are independently enforced by the privileged helper.
    internal static class ClawExNativeRules
    {
        internal static readonly int[] Watts = { 10,15,20,25,30,35 };
        internal static int Step(int watts,int direction) => direction > 0
            ? Watts.FirstOrDefault(w => w>watts,35)
            : Watts.LastOrDefault(w => w<watts,0);

        internal static bool WantsBar(DeviceFunction f) =>
            f.Action is "gamebar" or "widget" || f.Key == KeyCombo.Pack(0x47,win:true);

        internal static int Shortcut(string? id) => id switch
        {
            "mute"=>0xad, "volup"=>0xaf, "voldown"=>0xae, "play"=>0xb3, "next"=>0xb0, "previous"=>0xb1,
            "switchapp"=>KeyCombo.Pack(9,alt:true), "showdesktop"=>KeyCombo.Pack(0x44,win:true),
            "explorer"=>KeyCombo.Pack(0x45,win:true), "settings"=>KeyCombo.Pack(0x49,win:true),
            "notifications"=>KeyCombo.Pack(0x4e,win:true), "quicksettings"=>KeyCombo.Pack(0x41,win:true),
            "snip"=>KeyCombo.Pack(0x53,shift:true,win:true), "emoji"=>KeyCombo.Pack(0xbe,win:true),
            "clipboard"=>KeyCombo.Pack(0x56,win:true), "search"=>KeyCombo.Pack(0x53,win:true),
            _=>0
        };

        internal static readonly int[] Temperatures = { 40, 47, 50, 57, 64, 71, 78 };
        internal static readonly int[] Minimum = { 58, 70, 74, 76, 78, 80, 84 };
        internal static readonly string[] ButtonActions =
        {
            "menu", "quickmenu", "widget", "library", "gamebar", "taskview",
            "keyboard", "screenshot", "record", "taskmgr", "desktop", "none",
            "endurance", "gamepad", "mouse", "mute", "volup", "voldown",
            "play", "next", "previous", "switchapp", "showdesktop", "explorer",
            "settings", "notifications", "quicksettings", "snip", "emoji", "clipboard", "search"
        };
        internal static string Action(string? value, bool twice = false, bool quick = false) =>
            ButtonActions.Contains(value) ? value! : twice ? "none" : quick ? "quickmenu" : "menu";

        // 0x220029 was measured on the EX by the owner. The Quick Settings click
        // is event id 0x58 (low byte of MSIEvt) on the MSI Claw family, including the
        // CG3EM's inherited event protocol. Do not treat other notifications as buttons.
        internal static ClawFrontButton? ButtonOf(uint code) =>
            code == 0x220029 ? ClawFrontButton.MsiCenter
                : (code & 0xff) == 0x58 ? ClawFrontButton.QuickSettings : null;

        // A bounded, read-only notification sent by the elevated helper.
        internal static bool TryEvent(string token, out ClawFrontButton button, out int age)
        {
            button=default; age=0;
            int colon=token.IndexOf(':');
            if (colon < 4 || colon > 10 || !token.StartsWith("0x",StringComparison.Ordinal)
                || !uint.TryParse(token.AsSpan(2,colon-2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out uint code)
                || !int.TryParse(token.AsSpan(colon+1),NumberStyles.None,CultureInfo.InvariantCulture,out age)
                || age > 1500 || ButtonOf(code) is not ClawFrontButton known) return false;
            button=known;
            return true;
        }

        internal static DeviceFunction Function(DeviceButtonFunction? value, string? legacy, bool twice, bool quick)
        {
            if (value is { Key: > 0 } && (value.Key & ~0xfff) == 0 && KeyCombo.Key(value.Key) != 0)
                return DeviceFunction.Keyboard(value.Key);
            return DeviceFunction.Of(Action(value?.Action ?? legacy, twice, quick));
        }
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

    // One recognizer per physical button. Only clicks are reported: no invented hold gesture.
    // The original timestamp, rather than pipe delivery time, determines a double press.
    internal sealed class ClawClickGesture
    {
        internal const int DebounceMs = 120, DoubleMs = 450, DeliveryGraceMs = 200;
        private long? _last, _pending;

        internal void Reset() { _last=null; _pending=null; }

        // false = single, true = double. A delayed batch can contain an expired
        // single followed by a fresh click: return the previous single first.
        internal IReadOnlyList<bool> Press(long at, bool doubleEnabled)
        {
            if (_last is long last && at-last < DebounceMs) return Array.Empty<bool>();
            _last=at;
            if (!doubleEnabled)
            {
                _pending=null;
                return new[] { false };
            }
            if (_pending is long previous)
            {
                if (at-previous <= DoubleMs) { _pending=null; return new[] { true }; }
                _pending=at;
                return at-previous > 1500 ? Array.Empty<bool>() : new[] { false };
            }
            _pending=at;
            return Array.Empty<bool>();
        }

        internal bool Flush(long now)
        {
            if (_pending is not long previous || now-previous <= DoubleMs+DeliveryGraceMs) return false;
            _pending=null;
            return now-previous <= 1500;
        }
    }

}
