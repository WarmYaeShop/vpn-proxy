using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace EpicUA
{
    // The caller holds networkGate and verifies that the capture profile is unchanged.
    // Xray 26.10.31 publishes a fully built routing table atomically.
    static class HotRouting
    {
        static bool baselineInvalid;
        public static void Invalidate() { baselineInvalid = true; }
        public static void ResetBaseline() { baselineInvalid = false; }

        static string ConfigPath { get { return Path.Combine(Core.Dir, "chain.json"); } }

        static object Canonical(object value)
        {
            var dictionary = value as IDictionary<string, object>;
            if (dictionary != null)
            {
                var sorted = new SortedDictionary<string, object>(StringComparer.Ordinal);
                foreach (var pair in dictionary) sorted.Add(pair.Key, Canonical(pair.Value));
                return sorted;
            }
            var sequence = value as IEnumerable;
            if (sequence != null && !(value is string))
            {
                var items = new List<object>();
                foreach (var item in sequence) items.Add(Canonical(item));
                return items.ToArray();
            }
            return value;
        }

        static string FixedConfig(Dictionary<string, object> config)
        {
            var copy = new Dictionary<string, object>(config);
            copy.Remove("routing");
            return Json.Write(Canonical(copy));
        }

        public static bool SameInfrastructure(Dictionary<string, object> current, Dictionary<string, object> desired)
        {
            if (current == null || desired == null) return false;
            var services = Json.Arr(Json.Get(current, "api"), "services");
            return services != null && services.Any(x => Convert.ToString(x) == "RoutingService") &&
                FixedConfig(current) == FixedConfig(desired);
        }

        public static bool CanApply(Dictionary<string, object> desired)
        {
            if (baselineInvalid || !Core.Running || !File.Exists(ConfigPath)) return false;
            try
            {
                return SameInfrastructure(Json.Parse(File.ReadAllText(ConfigPath)) as Dictionary<string, object>, desired);
            }
            catch { return false; }
        }

        public static bool RecordOutbound(string tag, object outbound)
        {
            string staged = Path.Combine(Core.Dir, "outbound-state-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var config = Json.Parse(File.ReadAllText(ConfigPath)) as Dictionary<string, object>;
                var outbounds = Json.Arr(config, "outbounds");
                if (outbounds == null) return false;
                int index = Array.FindIndex(outbounds, item => Json.Str(item, "tag") == tag);
                if (index < 0) return false;
                outbounds[index] = outbound;
                File.WriteAllText(staged, Json.Write(config), new UTF8Encoding(false));
                File.Replace(staged, ConfigPath, null);
                return true;
            }
            catch { return false; }
            finally { try { if (File.Exists(staged)) File.Delete(staged); } catch { } }
        }

        static bool ReplaceRoutes(string file)
        {
            var start = new ProcessStartInfo(Core.Exe,
                "api adrules --server=127.0.0.1:10910 --timeout=5 \"" + file + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Core.Dir
            };
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEndAsync();
                var errors = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(8000))
                {
                    try { process.Kill(); } catch { }
                    return false;
                }
                if (!Task.WaitAll(new Task[] { output, errors }, 1000)) return false;
                return process.ExitCode == 0;
            }
        }

        // A non-null result requires the caller to report failure and restore the UI
        // setting. It must never fall back to restarting active networking here.
        public static string Apply(Dictionary<string, object> desired)
        {
            string suffix = Guid.NewGuid().ToString("N");
            string staged = Path.Combine(Core.Dir, "routing-next-" + suffix + ".json");
            string previous = Path.Combine(Core.Dir, "routing-previous-" + suffix + ".json");
            bool requested = false;
            try
            {
                string oldText = File.ReadAllText(ConfigPath);
                var current = Json.Parse(oldText) as Dictionary<string, object>;
                if (!Core.Running || !SameInfrastructure(current, desired))
                    return "Рабочая конфигурация изменилась. Переключение маршрута не применено.";
                // Write both files before contacting the core so rollback remains
                // available even if persisting the new full configuration fails.
                File.WriteAllText(previous, oldText, new UTF8Encoding(false));
                File.WriteAllText(staged, Json.Write(desired), new UTF8Encoding(false));
                requested = true;
                if (!ReplaceRoutes(staged)) throw new IOException("Routing API did not confirm replacement.");
                File.Replace(staged, ConfigPath, null);
                return null;
            }
            catch
            {
                bool restored = !requested;
                if (requested)
                {
                    try { restored = ReplaceRoutes(previous); } catch { }
                }
                return restored
                    ? "Не удалось применить маршрут. Сохранены прежние правила и действующие соединения."
                    : "Ядро не подтвердило восстановление правил. Состояние маршрута требует проверки; действующие процессы не перезапускались.";
            }
            finally
            {
                try { if (File.Exists(staged)) File.Delete(staged); } catch { }
                try { if (File.Exists(previous)) File.Delete(previous); } catch { }
            }
        }
    }
}
