using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace EpicUA {
    // Capture addresses only. Domain routing remains in Core, including the existing off switch.
    static class SdkCapture163 {
        static SdkAddressCache163 cache = new SdkAddressCache163(
            Path.Combine(Settings.Dir, "hoyo-sdk-addresses.json"), Dns.GetHostAddressesAsync,
            delegate { return DateTime.UtcNow; }, 1500);
        public static string Hosts() { return cache.Hosts(); }
    }

    sealed class SdkAddressCache163 {
        internal static readonly string[] Names = { "hk4e-sdk-os.hoyoverse.com", "hk4e-sdk-os-s.hoyoverse.com" };
        internal sealed class Entry { public long UtcTicks; public string[] Addresses; }
        readonly string path;
        readonly Func<string, Task<IPAddress[]>> resolve;
        readonly Func<DateTime> clock;
        readonly int budgetMs;
        readonly object gate = new object();
        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        readonly Dictionary<string, Task<IPAddress[]>> pending = new Dictionary<string, Task<IPAddress[]>>();
        DateTime nextLookup = DateTime.MinValue;
        bool loaded;

        internal SdkAddressCache163(string file, Func<string, Task<IPAddress[]>> resolver, Func<DateTime> utc, int budget) {
            path = file; resolve = resolver; clock = utc; budgetMs = budget;
        }
        internal static bool PublicV4(string value) {
            IPAddress ip;
            if (!IPAddress.TryParse(value, out ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != value) return false;
            byte[] b = ip.GetAddressBytes();
            return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224 &&
                !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] >= 16 && b[1] <= 31) &&
                !(b[0] == 192 && b[1] == 168) && !(b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }
        static bool Fresh(Entry e, DateTime now) {
            return e != null && e.UtcTicks <= now.Ticks && e.UtcTicks >= now.AddDays(-7).Ticks &&
                e.Addresses != null && e.Addresses.Length > 0 && e.Addresses.Length <= 16 && e.Addresses.All(PublicV4);
        }
        void Load(DateTime now) {
            loaded = true;
            try {
                if (!File.Exists(path) || new FileInfo(path).Length > 32768) return;
                var saved = new JavaScriptSerializer().Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path));
                foreach (string name in Names) { Entry e; if (saved != null && saved.TryGetValue(name, out e) && Fresh(e, now)) entries[name] = e; }
            } catch { } // A corrupt cache never prevents VPN startup or turns into wildcard capture.
        }
        void Save() {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temp, new JavaScriptSerializer().Serialize(entries), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            } catch { } finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
        }
        internal string Hosts() {
            lock (gate) {
                DateTime now = clock();
                if (!loaded) Load(now);
                bool changed = false;
                if (now >= nextLookup) {
                    nextLookup = now.AddMinutes(5);
                    foreach (string name in Names) if (!pending.ContainsKey(name)) {
                        try {
                            var task = resolve(name);
                            // Observe late failures without background profile/cache changes.
                            task.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                            pending[name] = task;
                        } catch { }
                    }
                    var timer = Stopwatch.StartNew();
                    foreach (string name in Names) {
                        Task<IPAddress[]> task;
                        if (!pending.TryGetValue(name, out task)) continue;
                        try {
                            int remaining = Math.Max(0, budgetMs - (int)timer.ElapsedMilliseconds);
                            if (!task.IsCompleted && !task.Wait(remaining)) continue;
                            var ips = task.GetAwaiter().GetResult().Select(a => a.ToString()).Where(PublicV4).Distinct().OrderBy(a => a, StringComparer.Ordinal).Take(16).ToArray();
                            if (ips.Length > 0) { entries[name] = new Entry { UtcTicks = now.Ticks, Addresses = ips }; changed = true; }
                        } catch { } finally { if (task.IsCompleted) pending.Remove(name); }
                    }
                }
                foreach (string name in Names) { Entry e; if (entries.TryGetValue(name, out e) && !Fresh(e, now)) { entries.Remove(name); changed = true; } }
                if (changed) Save();
                return string.Join(";", entries.Values.SelectMany(e => e.Addresses).Distinct().OrderBy(a => a, StringComparer.Ordinal).ToArray());
            }
        }
    }
}
