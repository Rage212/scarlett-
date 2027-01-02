using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    // Poll the elevated session's read-only WMI events for both physical Claw buttons.
    // Keyboard shortcuts and existing Scarlett actions are dispatched by MainWindow, not by the helper.
    internal static class ClawExFrontButton
    {
        private static CancellationTokenSource? _stop;
        internal static volatile bool Listening;
        internal static volatile bool HeardMsi;
        internal static volatile bool HeardQuick;
        internal static volatile string? LastEvent;

        internal static DeviceFunction Function(bool quick, bool twice)
        {
            var settings=SettingsStore.Data;
            return ClawExNativeRules.Function(
                quick ? twice ? settings.ClawQuickDouble : settings.ClawQuickPress
                      : twice ? settings.ClawMsiDouble : settings.ClawMsiPress,
                quick ? null : twice ? settings.ClawFrontButtonDoubleAction : settings.ClawFrontButtonAction,
                twice,quick);
        }

        internal static void Start(Action<DeviceFunction,bool> run)
        {
            if (!ClawExModel.Current || _stop!=null) return;
            _stop=new CancellationTokenSource();
            var token=_stop.Token;
            _=Task.Run(async () =>
            {
                var msi=new ClawClickGesture();
                var quick=new ClawClickGesture();
                long retryAt=0;
                void Reset()
                {
                    msi.Reset(); quick.Reset();
                    Listening=false; HeardMsi=false; HeardQuick=false; LastEvent=null; retryAt=0;
                }
                void Fire(bool isQuick, bool twice)
                {
                    var function=Function(isQuick,twice);
                    DebugLogger.Log("[Claw EX] "+(isQuick?"Quick Settings":"MSI Center")+" "+(twice?"double":"single")+": "+(function.IsKey?"key shortcut":function.Action));
                    if (isQuick || !function.IsNothing) run(function,isQuick);
                }
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (!PowerService.ScarlettControl || !ClawExBridge.Ready)
                        {
                            Reset();
                            await Task.Delay(450,token); continue;
                        }
                        if (Environment.TickCount64<retryAt) { await Task.Delay(500,token); continue; }
                        var reply=ClawExBridge.PollButtons();
                        if (reply?.StartsWith("buttons ",StringComparison.Ordinal)==true)
                        {
                            var fields=reply.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                            var events=new List<(ClawFrontButton Button,int Age)>();
                            foreach (var field in fields)
                            {
                                if (field.StartsWith("codes=",StringComparison.Ordinal))
                                {
                                    LastEvent=field.Substring(6);
                                    DebugLogger.Log("[Claw EX] firmware event "+LastEvent);
                                }
                                else if (field.StartsWith("msi=",StringComparison.Ordinal))
                                    DebugLogger.Log("[Claw EX] stopped "+field.Substring(4)+" restarting MSI component(s)");
                                else if (field.StartsWith("events=",StringComparison.Ordinal))
                                {
                                    foreach (var item in field.Substring(7).Split(','))
                                        if (ClawExNativeRules.TryEvent(item,out var button,out int age))
                                            events.Add((button,age));
                                }
                            }
                            if (fields.Length>=2 && fields[1]=="unavailable")
                            {
                                Reset(); retryAt=Environment.TickCount64+5000; continue;
                            }
                            Listening=true;
                            long now=Environment.TickCount64;
                            foreach (var item in events.OrderByDescending(e => e.Age))
                            {
                                bool isQuick=item.Button==ClawFrontButton.QuickSettings;
                                if (isQuick) HeardQuick=true; else HeardMsi=true;
                                var gesture=isQuick ? quick : msi;
                                foreach (bool twice in gesture.Press(now-item.Age,!Function(isQuick,true).IsNothing))
                                    Fire(isQuick,twice);
                            }
                            // Flush only after reading the queue; an unavailable/locked pipe may still hold a second click.
                            if (msi.Flush(now)) Fire(false,false);
                            if (quick.Flush(now)) Fire(true,false);
                        }
                        await Task.Delay(180,token);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e) { DebugLogger.Log("[Claw EX] front buttons: "+e.Message); }
                finally { Reset(); }
            },token);
        }

        internal static void Stop()
        {
            _stop?.Cancel();
            _stop=null;
        }
    }
}
