using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MapfV2
{
    /// <summary>
    /// One CSV row per episode (roadmap Phase 0 evaluation harness). Files go to
    /// &lt;project&gt;/EvalLogs in the editor, or &lt;build folder&gt;/EvalLogs for a player.
    /// Every number in the paper should be computed from these files by mapf_tools/analyze_eval.py.
    /// </summary>
    public static class EvalLogger
    {
        static StreamWriter writer;
        static List<string> columns;
        public static string LastPath { get; private set; }

        public static void Write(Dictionary<string, string> row)
        {
            if (writer == null) Open(row);
            row["timestamp"] = System.DateTime.Now.ToString("s");
            var cells = new List<string>();
            foreach (var c in columns) cells.Add(Escape(row.TryGetValue(c, out var v) ? v : ""));
            writer.WriteLine(string.Join(",", cells));
            writer.Flush();
        }

        static void Open(Dictionary<string, string> row)
        {
            var dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "EvalLogs"));
            Directory.CreateDirectory(dir);
            var s = MapfSettings.Instance;
            string tag = s.evalMode ? $"{Safe(s.condition)}_seed{s.evalSeed}" : $"train_{Safe(s.condition)}";
            LastPath = Path.Combine(dir, $"{tag}_{System.DateTime.Now:yyyyMMdd_HHmmss}_{System.Diagnostics.Process.GetCurrentProcess().Id}.csv");
            writer = new StreamWriter(LastPath, false, new System.Text.UTF8Encoding(false));
            columns = new List<string> { "timestamp" };
            columns.AddRange(row.Keys);
            writer.WriteLine(string.Join(",", columns));
            Debug.Log("[MAPFv2] Writing episode log to " + LastPath);
        }

        public static void Close() { writer?.Flush(); writer?.Close(); writer = null; }

        static string Safe(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s; }
        static string Escape(string v) => v.Contains(",") || v.Contains("\"") ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }
}
