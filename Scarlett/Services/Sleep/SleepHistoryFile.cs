using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace Scarlett.Services.Sleep
{
    /// <summary>
    /// The sleeps Adaptive hibernate learns from (<see cref="SleepRecord"/>), newest last, as a small JSON file in the state
    /// folder. Only the last <see cref="Keep"/> are kept. A file that can't be read is an empty history. Written
    /// whatever the Hibernate setting, so the habits are known by the time Adaptive is chosen (see Hibernation).
    /// </summary>
    internal sealed class SleepHistoryFile
    {
        public const string FileName = "sleep-history.json";
        public const int Keep = 80;

        private readonly string _path;

        public SleepHistoryFile(string path) => _path = path;

        public List<SleepRecord> Load()
        {
            var result = new List<SleepRecord>();
            try
            {
                if (!File.Exists(_path)) return result;
                if (JsonNode.Parse(File.ReadAllText(_path))?["sleeps"] is not JsonArray sleeps) return result;
                foreach (var node in sleeps)
                {
                    if (node is not JsonObject o) continue;
                    if (!DateTime.TryParse(Text(o["start"]), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var start)) continue;
                    if (Number(o["minutes"]) is not double minutes || minutes < 0) continue;
                    result.Add(new SleepRecord
                    {
                        Start = start,
                        Minutes = minutes,
                        OnBattery = Flag(o["onBattery"]),
                        WokeOnBattery = Flag(o["wokeOnBattery"]),
                        StartPercent = Number(o["startPercent"]),
                        EndPercent = Number(o["endPercent"]),
                        TimeoutSeconds = (int)(Number(o["timeoutSeconds"]) ?? 0),
                        Hibernated = Flag(o["hibernated"]),
                    });
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] hibernate: history unreadable: {ex.Message}");
                result.Clear();
            }
            return result;
        }

        public bool Save(IReadOnlyList<SleepRecord> records)
        {
            try
            {
                var sleeps = new JsonArray();
                foreach (var r in records.Skip(Math.Max(0, records.Count - Keep)))
                {
                    sleeps.Add(new JsonObject
                    {
                        ["start"] = r.Start.ToString("O", CultureInfo.InvariantCulture),
                        ["minutes"] = Math.Round(r.Minutes, 1),
                        ["onBattery"] = r.OnBattery,
                        ["wokeOnBattery"] = r.WokeOnBattery,
                        ["startPercent"] = r.StartPercent is double s ? Math.Round(s, 2) : null,
                        ["endPercent"] = r.EndPercent is double e ? Math.Round(e, 2) : null,
                        ["timeoutSeconds"] = r.TimeoutSeconds,
                        ["hibernated"] = r.Hibernated,
                    });
                }
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string temp = _path + ".tmp";
                File.WriteAllText(temp, new JsonObject { ["version"] = 1, ["sleeps"] = sleeps }.ToJsonString());
                File.Move(temp, _path, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Sleep] hibernate: history not saved: {ex.Message}");
                return false;
            }
        }

        private static string? Text(JsonNode? node)
        {
            try { return node?.GetValue<string>(); }
            catch { return null; }
        }

        private static double? Number(JsonNode? node)
        {
            try { return node?.GetValue<double>(); }
            catch { return null; }
        }

        private static bool Flag(JsonNode? node)
        {
            try { return node?.GetValue<bool>() ?? false; }
            catch { return false; }
        }
    }
}
