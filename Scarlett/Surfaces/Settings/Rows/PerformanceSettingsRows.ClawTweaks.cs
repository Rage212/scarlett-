using Microsoft.UI.Xaml;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Scarlett.Theming;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    internal sealed partial class PerformanceSettingsRows
    {
        private byte? _clawMode;
        private bool _clawModeBusy;
        private static readonly string[] ClawButtonLabels=
        {
            "Toggle Scarlett menu", "Toggle Scarlett overlay (Quick access)", "Scarlett Game Bar widget", "Scarlett library",
            "Xbox Game Bar", "Task view", "Touch keyboard", "Screenshot", "Record last moments",
            "Task Manager", "Toggle desktop controls", "Nothing",
            "Toggle Endurance mode", "Switch to gamepad", "Switch to desktop / mouse",
            "Mute / unmute", "Volume up", "Volume down", "Play / pause", "Next track", "Previous track",
            "Switch app", "Show desktop", "File Explorer", "Windows Settings", "Notifications",
            "Windows Quick Settings", "Snipping Tool", "Emoji panel", "Clipboard history", "Windows Search"
        };

        private PadRow[] ClawNativeRows() => ClawExModel.Current ?
        [
            PadRow.Section("MSI Claw device controls"),
            new PadRow
            {
                Label="Native hardware control",
                Glyph="\uE945", Fact=true,
                Detail="Scarlett controls the Claw directly and pauses verified MSI Center M background components while the helper is active. It does not uninstall MSI Center M or use Claw Tweaks.",
                Value=()=>ClawTweaksIntegration.BlocksNative?"Other controller installed":PowerService.ScarlettControl && ClawExBridge.Ready?"Active":"Select Scarlett",
            },
            new PadRow
            {
                Label="Endurance mode", Glyph="\uE945",
                Detail="Use firmware power control for this session. Switch off to return to your profile. Without a manual target, automatic control may continue.",
                Value=()=>ClawExBridge.Endurance?"On":"Off",
                Blocked=()=>NeedsPerformanceControl()??(!ClawExBridge.Ready?"Select Scarlett":null),
                Invoke=async () =>
                {
                    if(!await ClawExBridge.ToggleEnduranceAsync()) Host.ShowToast("Endurance mode was not confirmed.",NoticeKind.Error);
                    Settings.Refresh();
                },
            },
            ClawWattsRow(PowerSource.Battery),
            ClawWattsRow(PowerSource.Plugged),
            new PadRow
            {
                Label="Last MSI firmware event", Glyph="\uE765", Fact=true,
                Detail="Shows the most recent firmware notification. Both known front buttons are handled independently; other events are logged only.",
                Value=()=>ClawExFrontButton.LastEvent??"None received",
            },
            new PadRow
            {
                Label="MSI Center button", Glyph="\uE765", Fact=true,
                Detail="Change the physical button that used to open MSI Center M.",
                Value=()=>ButtonStatus(false),
            },
            ButtonRow(false,false),
            ButtonRow(false,true),
            new PadRow
            {
                Label="Xbox Game Bar / Quick Settings button", Glyph="\uE765", Fact=true,
                Detail="Change the other physical front button. Its click opens Scarlett Quick access by default. No separate controller app is needed.",
                Value=()=>ButtonStatus(true),
            },
            ButtonRow(true,false),
            ButtonRow(true,true),
            new PadRow
            {
                Label="Controller mode", Glyph="\uE7FC", Fact=true,
                Detail="Read the built-in controller's live mode. Use touch if gamepad navigation stops.",
                Value=()=>ClawExControllerMode.ModeName(_clawMode),
                ExtraLabel=()=>"Read",
                ExtraAction=()=>ReadClawMode(),
            },
            new PadRow
            {
                Label="Switch to gamepad (XInput)", Indent=true,
                Detail="Use the controller as an Xbox-style gamepad.",
                Blocked=()=>_clawModeBusy?"Waiting for controller":NeedsPerformanceControl()??(!ClawExBridge.Ready?"Select Scarlett to start the device helper":null),
                Invoke=()=>SetClawMode(1),
            },
            new PadRow
            {
                Label="Switch to desktop / mouse", Indent=true,
                Detail="Use the firmware desktop mode. Use touch or the hardware mode control to switch back.",
                Blocked=()=>_clawModeBusy?"Waiting for controller":NeedsPerformanceControl()??(!ClawExBridge.Ready?"Select Scarlett to start the device helper":null),
                Invoke=()=>SetClawMode(4),
            },
        ] : [];

        private PadRow ClawWattsRow(PowerSource source) => new()
        {
            Label=source==PowerSource.Battery?"Battery power preset":"Plugged-in power preset",
            Detail="Choose 10, 15, 20, 25, 30 or 35 W for the default profile. Game profiles take priority.",
            Value=()=>PowerService.Describe(PowerService.DefaultWatts(source)),
            Blocked=()=>ClawExBridge.Endurance?"Turn off Endurance first":NeedsPerformanceControl(),
            Adjust=dir=>
            {
                int w=Math.Max(10,ClawExNativeRules.Step(PowerService.DefaultWatts(source),dir));
                PowerService.SetManual(null,source,true);
                PowerService.RememberManual(null,source,w);
                PowerService.SetDefaultWatts(source,w);
                Settings.Refresh();
            }
        };

        private static string ButtonStatus(bool quick) =>
            (quick ? ClawExFrontButton.HeardQuick : ClawExFrontButton.HeardMsi) ? "Detected"
            : ClawExFrontButton.Listening ? "Listening" : PowerService.ScarlettControl ? "Not detected" : "Select Scarlett";

        private static string ButtonName(bool quick) => quick ? "Quick Settings button" : "MSI Center button";

        private static string ButtonActionName(DeviceFunction function)
        {
            if (function.IsKey) return ControllerMap.KeyName(function.Key);
            int index=Array.IndexOf(ClawExNativeRules.ButtonActions,function.Action);
            return index>=0 ? ClawButtonLabels[index] : "Nothing";
        }

        private PadRow ButtonRow(bool quick,bool twice) => new()
        {
            Label=twice?"Double press":"Single press", Glyph="\uE765", Indent=true, OpensPage=true,
            Detail=twice?"Optional second action. Nothing makes single presses run immediately; any other double-press action adds a short detection window."
                :"Choose a Scarlett or Windows action, or any keyboard key/combination.",
            Value=()=>ButtonActionName(ClawExFrontButton.Function(quick,twice)),
            Invoke=()=>OpenClawButtonActions(quick,twice),
        };

        private void SaveClawButton(bool quick,bool twice,DeviceFunction function)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            var data=SettingsStore.Data;
            var assignment=function.IsKey ? new DeviceButtonFunction { Key=function.Key }
                : new DeviceButtonFunction { Action=function.Action };
            if (quick)
            {
                if (twice) data.ClawQuickDouble=assignment; else data.ClawQuickPress=assignment;
            }
            else
            {
                if (twice) data.ClawMsiDouble=assignment; else data.ClawMsiPress=assignment;
            }
            string setting=quick ? twice ? nameof(ScarlettSettingsData.ClawQuickDouble) : nameof(ScarlettSettingsData.ClawQuickPress)
                : twice ? nameof(ScarlettSettingsData.ClawMsiDouble) : nameof(ScarlettSettingsData.ClawMsiPress);
            Saved(setting);
        }

        private void OpenClawButtonActions(bool quick,bool twice)
        {
            string title=ButtonName(quick)+" · "+(twice?"Double press":"Single press");
            var panel=new PadPanel(PanelSide.Full,"MSI Claw",title,settingsRows:true);
            var rows=new List<PadRow>();
            for (int i=0;i<ClawExNativeRules.ButtonActions.Length;i++)
            {
                string id=ClawExNativeRules.ButtonActions[i];
                rows.Add(new PadRow
                {
                    Label=ClawButtonLabels[i],
                    Value=()=>ClawExFrontButton.Function(quick,twice) is var current && !current.IsKey && current.Action==id ? "Selected" : "",
                    Invoke=()=>
                    {
                        SaveClawButton(quick,twice,DeviceFunction.Of(id));
                        panel.Back?.Invoke();
                        Settings.Refresh();
                    },
                });
            }
            rows.Add(new PadRow
            {
                Label="Custom keyboard shortcut", Glyph="\uE765", OpensPage=true,
                Detail="Pick a single key or combine Ctrl, Shift, Alt and Win with it.",
                Value=()=>ClawExFrontButton.Function(quick,twice) is var current && current.IsKey ? ControllerMap.KeyName(current.Key) : "",
                Invoke=()=>OpenClawKeyPicker(quick,twice,panel),
            });
            panel.List.SetRows(rows);
            Settings.OpenPage(panel,title);
        }

        private void OpenClawKeyPicker(bool quick,bool twice,PadPanel assign)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            string title=ButtonName(quick)+" · Keyboard shortcut";
            var panel=new PadPanel(PanelSide.Full,"MSI Claw",title,settingsRows:true);
            int? Current() => ClawExFrontButton.Function(quick,twice) is var current && current.IsKey ? current.Key : null;
            var picker=new KeyPicker(Current) { Margin=new Thickness(4,4,0,0), VerticalAlignment=VerticalAlignment.Top, Touched=panel.RequestFocus };
            panel.SetBody(picker);
            void Hints()
            {
                var hints=new List<(string,string)> { ("✥",L10n.Get("Move")), ("A",picker.PickHint) };
                if (picker.SaveHeldHint is { } held) hints.Add(("X",held));
                hints.Add(("LT / RT",L10n.Get("MoreKeys")));
                hints.Add(("B",L10n.Get("Back")));
                panel.SettingsHints=hints.ToArray();
                panel.SetHints(panel.SettingsHints);
                panel.List.RefreshValues();
            }
            picker.Moved+=Hints;
            picker.Picked+=key=>
            {
                SaveClawButton(quick,twice,DeviceFunction.Keyboard(key));
                panel.Back?.Invoke();
                assign.Back?.Invoke();
                Settings.Refresh();
            };
            panel.ExtraInput=button=>button!=PadButton.B && picker.Handle(button);
            Hints();
            Settings.OpenPage(panel,title,wide:true);
        }

        private async void SetClawMode(byte mode)
        {
            if(_clawModeBusy) return;
            _clawModeBusy=true;
            try
            {
                bool ok=await ClawExControllerMode.SetAsync(mode);
                _clawMode=ok?mode:await ClawExControllerMode.ReadAsync();
                if(!ok) Host.ShowToast("Controller mode was not confirmed.",NoticeKind.Error);
            }
            finally { _clawModeBusy=false; Settings.Rebuild(); }
        }
        private async void ReadClawMode()
        {
            if(_clawModeBusy) return;
            _clawModeBusy=true;
            try { _clawMode=await ClawExControllerMode.ReadAsync(); }
            finally { _clawModeBusy=false; Settings.Rebuild(); }
        }
    }
}
