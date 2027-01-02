using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace Scarlett.Services.Devices
{
    // A session-scoped elevated process. No installed service, driver, writable privileged script or raw WMI endpoint.
    // Its only accepted commands are fixed validated model-specific operations.
    internal static class ClawExBridge
    {
        private static readonly object Gate = new();
        private static string? _pipe;
        private static Process? _process;
        private static volatile bool _ready, _endurance;
        internal static bool Endurance => Ready && _endurance;

        internal static async Task<bool> ToggleEnduranceAsync()
        {
            bool ok=await Task.Run(() =>
            {
                lock(Gate)
                {
                    if(!Ready || !Power.PowerService.ScarlettControl) return false;
                    bool next=!_endurance;
                    if(Call(next?"endurance on":"endurance off")!="ok") return false;
                    _endurance=next;
                    return true;
                }
            });
            if(ok && !Endurance) Power.PowerService.Reapply();
            return ok;
        }
        private static volatile string? _lastFailure;
        internal static string? LastFailure => _lastFailure;
        private static bool Fail(string message)
        {
            _lastFailure = message;
            DebugLogger.Log("[Claw EX] " + message);
            return false;
        }
        internal static bool Ready { get { try { return _ready && _pipe != null && _process is { HasExited: false }; } catch { return false; } } }

        internal static bool OemRunning => FindControl(true);
        internal static bool ThirdPartyRunning => FindControl(false);
        internal static bool OtherControlRunning => OemRunning || ThirdPartyRunning;

        private static bool FindControl(bool oem)
        {
            Process[]? processes = null;
            try
            {
                processes = Process.GetProcesses();
                foreach (var p in processes)
                {
                    string name;
                    try { name = p.ProcessName; } catch (InvalidOperationException) { continue; }
                    if (oem
                        ? name.Equals("MSI_Center_M_Server", StringComparison.OrdinalIgnoreCase)
                            || name.StartsWith("MSI_Center_M_Server_", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("MSI.CentralServer", StringComparison.OrdinalIgnoreCase)
                        : name.Equals("HandheldCompanion", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("ClawConfigurator", StringComparison.OrdinalIgnoreCase)
                            || name.Contains("ClawTweaks", StringComparison.OrdinalIgnoreCase)
                            || name.Equals("XboxGamingBarHelper", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }
            catch { return true; }
            finally { if (processes != null) foreach (var p in processes) p.Dispose(); }
        }

        internal static Task<bool> StartAsync() => Task.Run(() =>
        {
            lock (Gate)
            {
                _lastFailure = null;
                if (!ClawExModel.Current) return Fail("MSI Claw EX model not detected");
                if (ThirdPartyRunning || ClawTweaksIntegration.NativeBlockedNow())
                    return Fail("Close or uninstall the other handheld hardware controller before switching");
                if (Ready)
                {
                    var current = Call("ping", 30);
                    return current == "ok" || Fail(current ?? "The running helper did not respond");
                }
                // A previous timed-out helper may still be restoring the OEM supervisor. Never
                // start a second writer or kill it while recovery is in progress.
                if (_process is { HasExited: false })
                {
                    if (_pipe != null) Call("quit", 10);
                    if (!_process.WaitForExit(5000)) return Fail("Previous Claw helper is still closing; retry in a moment");
                }
                try
                {
                    string? sid = WindowsIdentity.GetCurrent().User?.Value;
                    if (sid == null) return Fail("Windows user identity unavailable");
                    _pipe = "Scarlett.ClawEX." + Guid.NewGuid().ToString("N");
                    string script = ClawExScript.Text.Replace("__PIPE__", _pipe)
                        .Replace("__SID__", sid).Replace("__PARENT__", Environment.ProcessId.ToString());
                    // Use the checked, readable file loader shared by the other device backends.
                    using var staged = ElevatedScripts.Stage(script, "[Claw EX] handoff");
                    if (staged == null) { _pipe = null; return Fail("Could not stage the checked administrator helper"); }
                    _ready = false;
                    _process?.Dispose();
                    _process = null;
                    _process = Process.Start(new ProcessStartInfo
                    {
                        FileName = ElevatedCommand.PowerShell,
                        Arguments = staged.Arguments,
                        UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
                    });
                    // The WMI probe runs in the elevated child, not by asking the firmware to write a test value.
                    var timer = Stopwatch.StartNew();
                    while (timer.Elapsed < TimeSpan.FromSeconds(55))
                    {
                        if (_process == null || _process.HasExited) break;
                        var answer = Call("ping", 30);
                        if (answer == "ok" || answer?.StartsWith("ok recovery:", StringComparison.Ordinal) == true)
                        {
                            if (answer != "ok") DebugLogger.Log("[Claw EX] " + answer);
                            _endurance=false;
                            _ready = true;
                            return true;
                        }
                        if (answer?.StartsWith("error", StringComparison.Ordinal) == true)
                        {
                            Fail(answer.StartsWith("error ", StringComparison.Ordinal) ? answer.Substring(6) : answer);
                            break;
                        }
                        System.Threading.Thread.Sleep(150);
                    }
                }
                catch (System.ComponentModel.Win32Exception e)
                {
                    Fail($"Administrator helper launch failed (Windows error {e.NativeErrorCode}): {e.Message}");
                }
                catch (Exception e) { Fail("Helper start: " + e.Message); }
                _ready = false;
                // Probe errors normally end the helper and restart MSI. On a missed response,
                // request its own safe shutdown rather than abandoning a running controller.
                try
                {
                    if (_process is { HasExited: false } && _pipe != null)
                    {
                        Call("quit", 10);
                        _process.WaitForExit(5000);
                    }
                    if (_process is { HasExited: true })
                    {
                        DebugLogger.Log($"[Claw EX] helper exited with {_process.ExitCode}");
                        if (_lastFailure == null) Fail($"Helper exited with code {_process.ExitCode}");
                        _pipe = null;
                    }
                }
                catch (Exception e) { DebugLogger.Log("[Claw EX] helper cleanup: " + e.Message); }
                if (_lastFailure == null) Fail("Helper did not complete its startup probe; try again");
                return false;
            }
        });

        internal static string? Call(string command, int timeoutSeconds = 10)
        {
            lock (Gate)
            {
                if (_pipe == null || _process == null || _process.HasExited) return null;
                try
                {
                    using var client = new NamedPipeClientStream(".", _pipe, PipeDirection.InOut, PipeOptions.Asynchronous,
                        TokenImpersonationLevel.Identification);
                    client.Connect(250);
                    using var writer = new StreamWriter(client, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                    using var reader = new StreamReader(client, Encoding.UTF8, false, 1024, true);
                    writer.WriteLine(command);
                    var reply = reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(timeoutSeconds)).GetAwaiter().GetResult();
                    if (reply?.StartsWith("error", StringComparison.Ordinal) == true)
                        DebugLogger.Log("[Claw EX] " + reply);
                    return reply;
                }
                catch (Exception e) { DebugLogger.Log("[Claw EX] bridge: " + e.Message); return null; }
            }
        }

        // Never wait behind a hardware write or elevation just to poll for a button.
        internal static string? PollButtons()
        {
            if (!System.Threading.Monitor.TryEnter(Gate)) return null;
            try { return Ready ? Call("buttons", 10) : null; }
            finally { System.Threading.Monitor.Exit(Gate); }
        }

        internal static bool Stop()
        {
            lock (Gate)
            {
                _lastFailure = null;
                if (_process == null || _process.HasExited) { _ready=false; _pipe=null; return true; }
                var answer = Call("quit", 30);
                if (answer != "ok") return Fail(answer ?? "The helper did not confirm safe shutdown");
                _ready = false;
                if (!_process.WaitForExit(5000)) return Fail("Helper has not finished restoring MSI Center M");
                _pipe = null;
                _process.Dispose();
                _process = null;
                return true;
            }
        }
    }
}
