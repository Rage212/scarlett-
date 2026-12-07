using Scarlett.Services;
using System;
using System.IO;
using System.Threading.Tasks;

namespace Scarlett.Pages
{
    // Developer frame-time runs (with LocalState\dev-frame-probe present): writing LocalState\dev-perf-run starts a fixed
    // walk through Home, the tabs, the shelves, panels and the game page, driven through the same controller path as
    // real presses, with each part measured as its own [Frame] segment. It never presses A or anything that launches,
    // installs or changes settings.
    public sealed partial class ShellPage
    {
        private Microsoft.UI.Dispatching.DispatcherQueueTimer? _perfWatch;
        private bool _perfRunning;

        private void StartPerfProbe()
        {
            FrameProbe.StartIfRequested(() => $"{_tab}{(_panels.Count > 0 ? " +panel" : "")}{(_pageOpen ? " +page" : "")}");
            if (!FrameProbe.Enabled) return;
            _perfWatch = DispatcherQueue.CreateTimer();
            _perfWatch.Interval = TimeSpan.FromSeconds(2);
            _perfWatch.Tick += (_, _) =>
            {
                if (_perfRunning) return;
                var flag = Path.Combine(Windows.Storage.ApplicationData.Current.LocalFolder.Path, "dev-perf-run");
                if (!File.Exists(flag)) return;
                try { File.Delete(flag); } catch { return; }
                _ = RunPerfWalkAsync();
            };
            _perfWatch.Start();
        }

        private async Task RunPerfWalkAsync()
        {
            _perfRunning = true;
            DebugLogger.Log("[Frame] walk start");
            try
            {
                CloseAllPanels();
                CloseLaunch();
                ShowTab(Tab.Home);
                await Wait(1500);

                await Seg("home-idle", async () => await Wait(3000));
                await Seg("home-step", async () => { await Press(PadButton.Right, 8, 250); await Press(PadButton.Left, 8, 250); });
                await Seg("home-held", async () => { await Press(PadButton.Right, 10, 95); await Press(PadButton.Left, 10, 95); });

                await Seg("tabs-switch", async () =>
                {
                    for (int i = 0; i < 5; i++) { await Press(PadButton.RB, 1, 900); }
                    ShowTab(Tab.Home);
                    await Wait(900);
                });

                await Seg("library-open", async () => { ShowTab(Tab.Library); await Wait(1500); });
                await Seg("library-held", async () => { await Press(PadButton.Down, 10, 95); await Press(PadButton.Right, 4, 95); await Press(PadButton.Up, 10, 95); });
                await Seg("library-step", async () => { await Press(PadButton.Down, 6, 250); await Press(PadButton.Up, 6, 250); });

                if (IsTabVisible(Tab.GamePass))
                {
                    await Seg("gamepass-open", async () => { ShowTab(Tab.GamePass); await Wait(1500); });
                    await Seg("gamepass-shelves", async () => { await Press(PadButton.Down, 6, 250); await Press(PadButton.Up, 6, 250); });
                    await Seg("gamepass-held", async () => { await Press(PadButton.Right, 12, 95); await Press(PadButton.Left, 12, 95); });
                }
                if (IsTabVisible(Tab.Store))
                {
                    await Seg("store-open", async () => { ShowTab(Tab.Store); await Wait(1500); });
                    await Seg("store-shelves", async () => { await Press(PadButton.Down, 5, 250); await Press(PadButton.Up, 5, 250); });
                    await Seg("store-held", async () => { await Press(PadButton.Right, 12, 95); await Press(PadButton.Left, 12, 95); });
                }

                ShowTab(Tab.Home);
                await Wait(1000);
                await Seg("panel-system", async () => { await Press(PadButton.View, 1, 600); await Press(PadButton.Down, 6, 150); await Press(PadButton.B, 1, 600); });
                await Seg("panel-options", async () => { await Press(PadButton.Menu, 1, 600); await Press(PadButton.Down, 4, 150); await Press(PadButton.B, 1, 600); });

                if (_recent.Count > 0)
                {
                    var game = _recent[Math.Min(1, _recent.Count - 1)];
                    await Seg("gamepage", async () =>
                    {
                        for (int i = 0; i < 2; i++)
                        {
                            OpenLaunch(game);
                            await Wait(1500);
                            await Press(PadButton.Down, 1, 300);
                            await Press(PadButton.Right, 3, 200);
                            await Press(PadButton.Up, 1, 300);
                            await Press(PadButton.B, 1, 1000);
                        }
                    });
                }
                ShowTab(Tab.Home);
                FrameProbe.Segment("idle");
            }
            catch (Exception ex) { DebugLogger.Log($"[Frame] walk failed: {ex}"); }
            finally
            {
                _perfRunning = false;
                DebugLogger.Log("[Frame] walk end");
            }
        }

        private static async Task Seg(string name, Func<Task> body)
        {
            FrameProbe.Segment(name);
            await body();
            FrameProbe.Segment("between");
        }

        private static Task Wait(int ms) => Task.Delay(ms);

        private async Task Press(PadButton b, int times, int gapMs)
        {
            for (int i = 0; i < times; i++)
            {
                if (_panels.Count == 0 && !_pageOpen && b is PadButton.A) return; // never launch anything
                long t = FrameProbe.Stamp();
                OnPad(b);
                FrameProbe.AddWorkSince("input", t);
                await Task.Delay(gapMs);
            }
        }
    }
}
