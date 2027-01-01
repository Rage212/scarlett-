using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.HostApi;
using System;
using System.Collections.Generic;
using System.Linq;
using Abi = Scarlett.Services.Devices.IntelIgclAbi;

namespace Scarlett.Surfaces
{
    internal sealed partial class GameMenuSurface
    {
        private bool _intelMenuBusy;
        private bool IntelTarget(out string? exe)
        {
            exe=null;
            if (_menuHome) return true;
            if (_menuGame == null) return false;
            var hwnd=GameSession.MainWindow(_menuGame,includeHidden:true);
            if(hwnd==IntPtr.Zero) return false;
            exe=ClawIntelGraphics.Executable(DesktopControlsService.WindowProcessId(hwnd));
            return exe!=null;
        }
        private string IntelFrameGenCaption()
        {
            if(!IntelTarget(out var exe)) return "Open beside a game";
            return ClawIntelGraphics.Cached(Abi.FrameGeneration,exe)?.Caption(Abi.FrameGeneration) ?? "Choose";
        }
        private async void MenuPickXeSS()
        {
            if(_intelMenuBusy) return;
            if(!IntelTarget(out var exe))
            {
                ShowToast("Open beside a running library game, or use Performance settings for the global override.",NoticeKind.Error);
                return;
            }
            _intelMenuBusy=true;
            try
            {
                var state=await ClawIntelGraphics.ReadAsync(Abi.FrameGeneration,exe);
                if(!_menuOpen || !IntelTarget(out var current) || !string.Equals(exe,current,StringComparison.OrdinalIgnoreCase)) return;
                if(!state.Ok) { ShowToast(state.Error??"Intel frame generation unavailable",NoticeKind.Error); Local(_=>{}); return; }
                var options = new List<(string Label,bool Current,Action Pick)>();
                for(uint i=0;i<(uint)Abi.FrameGenerationLabels.Length;i++)
                {
                    if(!Abi.Supports(state.Supported,i)) continue;
                    uint value=i;
                    options.Add((Abi.FrameGenerationLabels[(int)i],state.Value==i && (exe==null || state.Scope==1),
                        ()=>MenuSetXeSS(exe,value,false)));
                }
                if(exe!=null)
                    options.Add(("Use global profile (all Intel settings)",state.Scope is 0 or 2,()=>MenuSetXeSS(exe,0,true)));
                Local(_=>{});
                OpenPicker(exe==null?"XeSS FG override · Global":
                    "XeSS FG override · "+exe+" (game profile; affects Intel profile scope)", options);
            }
            finally { _intelMenuBusy=false; }
        }
        private async void MenuSetXeSS(string? exe,uint value,bool inherit)
        {
            if(_intelMenuBusy || !_menuOpen || !IntelTarget(out var current) ||
                !string.Equals(exe,current,StringComparison.OrdinalIgnoreCase)) return;
            _intelMenuBusy=true;
            try
            {
                var state=inherit && exe!=null ? await ClawIntelGraphics.UseGlobalAsync(Abi.FrameGeneration,exe) :
                    await ClawIntelGraphics.SetAsync(Abi.FrameGeneration,value,exe);
                if(state.Ok)
                    ShowToast((inherit?"Global Intel profile restored":"XeSS FG override: "+Abi.Label(Abi.FrameGeneration,value))+
                        ". Restart game if needed; enable XeSS FG in game.");
                else ShowToast(state.Error??"Override not confirmed",NoticeKind.Error);
                if(_menuOpen) Local(_=>{});
            }
            finally { _intelMenuBusy=false; }
        }
    }
}
