using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Linq;

namespace Scarlett.Surfaces
{
    internal sealed partial class PerformanceSettingsRows
    {
        private byte? _clawMode;
        private bool _clawModeBusy;
        private static readonly string[] ClawButtonLabels={"Scarlett menu","Scarlett library","Xbox Game Bar","Screenshot","Nothing"};

        private PadRow[] ClawNativeRows() => ClawExModel.Current ?
        [
            PadRow.Section("MSI Claw device controls"),
            new PadRow
            {
                Label="Native hardware control",
                Glyph="\uE945", Fact=true,
                Detail="Scarlett controls the Claw directly. It does not install or launch Claw Tweaks. Choose Scarlett in Performance control; close or uninstall other hardware control tools first.",
                Value=()=>ClawTweaksIntegration.BlocksNative?"Other controller installed":PowerService.ScarlettControl && ClawExBridge.Ready?"Active":"Select Scarlett",
            },
            new PadRow
            {
                Label="MSI front button", Glyph="\uE765", Fact=true,
                Detail="Listens for the measured MSI firmware button event. Which physical front button produces it must be checked on your Claw. Other button codes are ignored.",
                Value=()=>ClawExFrontButton.Heard?"Detected":ClawExFrontButton.Listening?"Listening":PowerService.ScarlettControl?"Not detected":"Select Scarlett",
            },
            ButtonRow(false),
            ButtonRow(true),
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

        private PadRow ButtonRow(bool twice) => new()
        {
            Label=twice?"Double press":"Single press", Glyph="\uE765", Indent=true,
            Detail=twice?"Optional second action. When set, single presses wait briefly to distinguish a double press.":"Choose what the detected MSI button does.",
            Options=ClawButtonLabels,
            Selected=()=>Array.IndexOf(ClawExNativeRules.ButtonActions,ClawExNativeRules.Action(twice?SettingsStore.Data.ClawFrontButtonDoubleAction:SettingsStore.Data.ClawFrontButtonAction,twice)),
            Choose=i=>
            {
                if(twice) SettingsStore.Data.ClawFrontButtonDoubleAction=ClawExNativeRules.ButtonActions[i];
                else SettingsStore.Data.ClawFrontButtonAction=ClawExNativeRules.ButtonActions[i];
                SettingsStore.Save();
            }
        };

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
