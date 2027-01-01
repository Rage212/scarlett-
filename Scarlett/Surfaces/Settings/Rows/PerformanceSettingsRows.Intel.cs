using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Services;
using Scarlett.Services.Devices;
using System;
using System.Collections.Generic;
using Abi = Scarlett.Services.Devices.IntelIgclAbi;

namespace Scarlett.Surfaces
{
    internal sealed partial class PerformanceSettingsRows
    {
        private bool _intelSettingsBusy;
        private PadRow[] IntelGraphicsRows()
        {
            if(!ClawExModel.Current) return [];
            var rows=new List<PadRow> {PadRow.Section("Intel graphics · Global")};
            AddIntelRows(rows, Abi.FrameGeneration, "XeSS frame generation override",
                "Driver multiplier for compatible games. Enable native XeSS frame generation in the game first; restart if required. Choose Application default to remove the multiplier override.");
            AddIntelRows(rows, Abi.LowLatency, "Intel low latency",
                "Driver XeLL latency mode where supported. Boost may increase power consumption.");
            return rows.ToArray();
        }
        private void AddIntelRows(List<PadRow> rows,uint feature,string title,string detail)
        {
            rows.Add(new PadRow
            {
                Label=title, Glyph="\uE7FC", Fact=true, Detail=detail,
                Value=()=>ClawIntelGraphics.Cached(feature,null)?.Caption(feature)??"Read driver",
                ExtraLabel=()=>_intelSettingsBusy?"Reading…":"Read",
                ExtraAction=()=>ReadIntelSetting(feature),
            });
            for(uint i=0;i<(uint)Abi.Labels(feature).Length;i++)
            {
                uint value=i;
                rows.Add(new PadRow
                {
                    Label=Abi.Label(feature,value), Indent=true,
                    Value=()=>ClawIntelGraphics.Cached(feature,null) is {Ok:true,Value:var v} && v==value?"Selected":"",
                    Blocked=()=>_intelSettingsBusy?"Waiting for Intel driver":
                        ClawTweaksIntegration.BlocksNative?"Remove Claw Tweaks":
                        ClawIntelGraphics.Cached(feature,null) is not {Ok:true}?"Read driver first":
                        !Abi.Supports(ClawIntelGraphics.Cached(feature,null)!.Supported,value)?"Not supported by driver":null,
                    Invoke=()=>SetIntelSetting(feature,value)
                });
            }
        }
        private async void ReadIntelSetting(uint feature)
        {
            if(_intelSettingsBusy) return;
            _intelSettingsBusy=true;
            try
            {
                var state=await ClawIntelGraphics.ReadAsync(feature);
                if(!state.Ok) Host.ShowToast(state.Error??"Intel driver read failed",NoticeKind.Error);
            }
            finally { _intelSettingsBusy=false; Settings.Refresh(); }
        }
        private async void SetIntelSetting(uint feature,uint value)
        {
            if(_intelSettingsBusy) return;
            _intelSettingsBusy=true;
            try
            {
                var state=await ClawIntelGraphics.SetAsync(feature,value);
                Host.ShowToast(state.Ok?"Intel override confirmed: "+Abi.Label(feature,value):state.Error??"Intel override failed",
                    state.Ok?NoticeKind.Info:NoticeKind.Error);
            }
            finally { _intelSettingsBusy=false; Settings.Refresh(); }
        }
    }
}
