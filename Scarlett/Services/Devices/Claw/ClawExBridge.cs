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
        internal static bool Ready { get { try { return _pipe != null && _process is { HasExited: false }; } catch { return false; } } }

        internal static bool OtherControlRunning
        {
            get
            {
                try
                {
                    foreach (var p in Process.GetProcesses())
                    {
                        using (p)
                        {
                            if (p.ProcessName.StartsWith("MSI_Center_M_Server", StringComparison.OrdinalIgnoreCase)
                                || p.ProcessName.Equals("MSI.CentralServer", StringComparison.OrdinalIgnoreCase)
                                || p.ProcessName.Equals("HandheldCompanion", StringComparison.OrdinalIgnoreCase)
                                || p.ProcessName.Contains("ClawConfigurator", StringComparison.OrdinalIgnoreCase)
                                || p.ProcessName.Contains("ClawTweaks", StringComparison.OrdinalIgnoreCase))
                                return true;
                        }
                    }
                    return false;
                }
                catch { return true; }
            }
        }

        internal static Task<bool> StartAsync() => Task.Run(() =>
        {
            lock (Gate)
            {
                if (!ClawExModel.Current || OtherControlRunning) return false;
                if (Ready) return Call("ping") == "ok";
                try
                {
                    string? sid = WindowsIdentity.GetCurrent().User?.Value;
                    if (sid == null) return false;
                    _pipe = "Scarlett.ClawEX." + Guid.NewGuid().ToString("N");
                    string script = ClawExScript.Text.Replace("__PIPE__", _pipe)
                        .Replace("__SID__", sid).Replace("__PARENT__", Environment.ProcessId.ToString());
                    string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                    _process?.Dispose();
                    _process = Process.Start(new ProcessStartInfo
                    {
                        FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                        Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encoded,
                        UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
                    });
                    // The WMI probe runs in the elevated child, not by asking the firmware to write a test value.
                    for (int i = 0; i < 40; i++)
                    {
                        if (_process == null || _process.HasExited) break;
                        if (Call("ping") == "ok") return true;
                        System.Threading.Thread.Sleep(150);
                    }
                }
                catch (Exception e) { DebugLogger.Log("[Claw EX] helper start: " + e.Message); }
                _pipe = null;
                return false;
            }
        });

        internal static string? Call(string command)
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
                    var reply = reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
                    if (reply?.StartsWith("error", StringComparison.Ordinal) == true)
                        DebugLogger.Log("[Claw EX] " + reply);
                    return reply;
                }
                catch (Exception e) { DebugLogger.Log("[Claw EX] bridge: " + e.Message); return null; }
            }
        }

        internal static bool Stop()
        {
            lock (Gate)
            {
                if (!Ready) return true;
                bool ok = Call("quit") == "ok";
                if (!ok) return false;
                _pipe = null;
                _process?.Dispose();
                _process = null;
                return true;
            }
        }
    }
}
