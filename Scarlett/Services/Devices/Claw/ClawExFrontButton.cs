using Scarlett.Services.Power;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    // Poll the elevated session's read-only WMI event queue; no foreign input injection or helper app.
    internal static class ClawExFrontButton
    {
        private static CancellationTokenSource? _stop;
        internal static volatile bool Listening;
        internal static volatile bool Heard;
        internal static void Start(Action<string> run)
        {
            if (!ClawExModel.Current || _stop!=null) return;
            _stop=new CancellationTokenSource();
            var token=_stop.Token;
            _=Task.Run(async () =>
            {
                long first=0;
                long retryAt=0;
                try
                {
                    while (!token.IsCancellationRequested)
                    {
                        if (!PowerService.ScarlettControl || !ClawExBridge.Ready)
                        {
                            first=0; Listening=false; Heard=false; retryAt=0;
                            await Task.Delay(450,token); continue;
                        }
                        if (Environment.TickCount64<retryAt) { await Task.Delay(500,token); continue; }
                        var reply=ClawExBridge.PollButtons();
                        if (reply=="buttons unavailable") { retryAt=Environment.TickCount64+5000; Listening=false; continue; }
                        if (reply?.StartsWith("buttons ",StringComparison.Ordinal)==true)
                        {
                            Listening=true;
                            if (int.TryParse(reply.Substring(8),out int count) && count is >=1 and <=2)
                            {
                                Heard=true;
                                long now=Environment.TickCount64;
                                string twice=ClawExNativeRules.Action(SettingsStore.Data.ClawFrontButtonDoubleAction,true);
                                if (twice=="none")
                                {
                                    first=0; run(ClawExNativeRules.Action(SettingsStore.Data.ClawFrontButtonAction));
                                }
                                else if (count==2 || (first!=0 && now-first<=450))
                                {
                                    first=0; run(twice);
                                }
                                else
                                {
                                    if (first!=0) run(ClawExNativeRules.Action(SettingsStore.Data.ClawFrontButtonAction));
                                    first=now;
                                }
                            }
                        }
                        if (first!=0 && Environment.TickCount64-first>450)
                        {
                            first=0; run(ClawExNativeRules.Action(SettingsStore.Data.ClawFrontButtonAction));
                        }
                        await Task.Delay(180,token);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e) { DebugLogger.Log("[Claw EX] front button: "+e.Message); }
                finally { Listening=false; Heard=false; }
            },token);
        }

        internal static void Stop()
        {
            _stop?.Cancel();
            _stop=null;
        }
    }
}
