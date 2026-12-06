using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace EpicUA {
    static class GenshinPreflight {
        public static LaneCheck[] Plan(Settings settings) {
            Settings s = settings.Snapshot();
            int gamePort = s.VpnAll ? Core.AllPort : Core.GenPort;
            int paymentPort = s.VpnAll ? Core.AllPort : Core.Port;
            return new[] {
                new LaneCheck { Name = "Epic вход (Genshin)", Host = "api.epicgames.dev", Port = gamePort,
                    Enabled = s.VpnAll || s.GenshinCaptureEnabled || s.EpicOn, Detail = "Не проверено" },
                new LaneCheck { Name = "Капча (hCaptcha)", Host = "hcaptcha.com", Port = s.VpnAll ? Core.AllPort : Core.LoginPort,
                    Enabled = s.VpnAll || s.GenshinCaptureEnabled, Detail = "Не проверено" },
                new LaneCheck { Name = "Оплата (EpicWebHelper)", Host = "payment-website-pci.ol.epicgames.com", Port = paymentPort,
                    Enabled = s.VpnAll || s.EpicOn, Detail = "Не проверено" }
            };
        }

        public static Task<LaneCheck[]> ProbeAsync(Settings settings) {
            LaneCheck[] plan = Plan(settings);
            return Task.WhenAll(plan.Select(check => Task.Run(() => {
                LaneDiagnostics.Probe(check);
                if (check.Enabled && check.Ok)
                    check.Detail += " · Проверен только HTTPS-транспорт; вход, капча и покупка требуют проверки в игре";
                return check;
            })));
        }
    }

    static class Diagnostics151 {
        const int TailBytes = 65536;
        const int TailLines = 120;
        // Log contents are untrusted. Only fixed vocabulary and validated timestamps/statuses
        // leave this boundary, so unknown passwords, addresses and subscription tokens cannot leak.
        static readonly string[] SafeEvents = {
            "ИНТЕРНЕТ НЕ ОТВЕЧАЕТ", "интернет вернулся", "медленно", "норма",
            "ProxyBridge", "WinDivert", "FWP_E_IN_USE", "SOCKS", "TLS", "HTTPS",
            "timeout", "timed out", "connection refused", "connection reset", "access denied",
            "failed", "error", "warning", "accepted", "rejected", "closed",
            "запущен", "готов", "Ошибка запуска", "правила применены", "смена маршрута не удалась",
            "Перехват трафика восстановлен", "VPN завис", "проверка VPN", "проверка приложений",
            "приложение открыто", "приложение закрыто", "обновление подписки", "не отвечает",
            "нет подтверждения", "Выключено", "Не проверено", "IOException", "SocketException",
            "AuthenticationException", "InvalidOperationException"
        };

        public static string SanitizeLogLine(string line) {
            if (string.IsNullOrEmpty(line)) return "[details omitted]";
            if (line.Length > 4096) line = line.Substring(0, 4096);
            var fields = new List<string>();
            Match timestamp = Regex.Match(line, @"^\s*(?:\d{4}[-/]\d{2}[-/]\d{2}[ T]|\d{2}\.\d{2} )\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?");
            if (timestamp.Success) fields.Add(timestamp.Value.Trim());
            foreach (string token in SafeEvents)
                if (Regex.IsMatch(line, @"(?<![\p{L}\p{N}_])" + Regex.Escape(token) + @"(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase))
                    fields.Add(token);
            Match http = Regex.Match(line, @"\bHTTP/[12](?:\.\d)? +([1-5]\d{2})(?!\d)");
            if (http.Success) fields.Add("HTTP " + http.Groups[1].Value);
            if (line.IndexOf("2150760458", StringComparison.Ordinal) >= 0 || line.IndexOf("0x8032000A", StringComparison.OrdinalIgnoreCase) >= 0)
                fields.Add("WinDivert FWP_E_IN_USE (0x8032000A)");
            return fields.Count == 0 ? "[details omitted]" : string.Join(" | ", fields.ToArray());
        }

        public static void SaveReport(string path, Settings settings, LaneCheck[] cachedChecks, LaneCheck[] preflightChecks) {
            Settings s = settings.Snapshot();
            var report = new StringBuilder();
            report.AppendLine("VPN Proxy local diagnostic report");
            report.AppendLine("Version " + Updater.Version);
            report.AppendLine("Created " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
            report.AppendLine("OS " + Environment.OSVersion.Version + "; 64-bit OS=" + Environment.Is64BitOperatingSystem);
            report.AppendLine("Logs contain only allowlisted event labels; arbitrary message text is omitted.");
            report.AppendLine("HTTPS response including 403/404 confirms transport only. Test sign-in, captcha and checkout in the game.");
            report.AppendLine();
            report.AppendLine("Settings snapshot");
            report.AppendLine("All=" + s.VpnAll + "; Epic=" + s.EpicOn + "; EpicViaVPN=" + s.VpnEpic + "; Genshin=" + s.VpnGenshin);
            report.AppendLine("PayStatic=" + s.PayStatic + "; HasPay=" + s.HasPay + "; HasProxy=" + s.HasProxy + "; PayOnly=" + s.PayOnly + "; SaveTraffic=" + s.SaveTraffic);
            report.AppendLine("ServerSelected=" + !string.IsNullOrEmpty(s.VpnServer) + "; AutoServer=" + s.AutoServer);
            report.AppendLine();
            report.AppendLine("Process presence at report time");
            foreach (string process in new[] { "VPNProxy", "vpnproxy-core", "ProxyBridge_CLI", "GenshinImpact", "launcher_epic", "ZFGameBrowser", "EpicGamesLauncher", "EpicWebHelper", "EOSOverlayRenderer-Win64-Shipping" }) {
                try { report.AppendLine(process + "=" + Procs.Any(process)); }
                catch { report.AppendLine(process + "=unknown"); }
            }
            AppendChecks(report, "Lane status (cached)", LaneDiagnostics.Plan(s), cachedChecks);
            AppendChecks(report, "Genshin preflight (cached)", GenshinPreflight.Plan(s), preflightChecks);
            ConnectionJournal164.AppendReport(report);
            foreach (string relativePath in new[] { "net-health.log", "log.txt", "core/core.log", "core/access.log" }) {
                report.AppendLine();
                report.AppendLine("Recent events from " + relativePath + " (max 64 KiB / 120 lines)");
                AppendLog(report, Path.Combine(Settings.Dir, relativePath));
            }
            File.WriteAllText(path, report.ToString(), new UTF8Encoding(true));
        }

        static void AppendChecks(StringBuilder report, string title, LaneCheck[] plan, LaneCheck[] cached) {
            report.AppendLine();
            report.AppendLine(title);
            foreach (LaneCheck expected in plan) {
                LaneCheck check = cached == null ? null : cached.FirstOrDefault(item => item != null && item.Name == expected.Name && item.Port == expected.Port && item.Enabled == expected.Enabled);
                string state = !expected.Enabled ? "disabled" : check == null || check.Checked == DateTime.MinValue ? "unchecked" : check.Ok ? "transport confirmed" : "unconfirmed";
                report.Append(expected.Name + " | port=" + expected.Port + " | " + state);
                if (check != null && check.Checked != DateTime.MinValue) {
                    report.Append(" | checked=" + check.Checked.ToString("yyyy-MM-dd HH:mm:ss"));
                    report.Append(" | " + SanitizeLogLine(check.Detail));
                    Match country = Regex.Match(check.Detail ?? "", @"^(?:Выход )?([A-Z]{2}) · ");
                    if (country.Success) report.Append(" | country=" + country.Groups[1].Value);
                }
                report.AppendLine();
            }
        }

        static void AppendLog(StringBuilder report, string path) {
            try {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    long start = Math.Max(0, stream.Length - TailBytes);
                    stream.Seek(start, SeekOrigin.Begin);
                    byte[] buffer = new byte[TailBytes];
                    int total = 0;
                    while (total < buffer.Length) {
                        int read = stream.Read(buffer, total, buffer.Length - total);
                        if (read == 0) break;
                        total += read;
                    }
                    string text = Encoding.UTF8.GetString(buffer, 0, total);
                    string[] lines = text.Split('\n');
                    int first = Math.Max(start > 0 ? 1 : 0, lines.Length - TailLines);
                    for (int i = first; i < lines.Length; i++)
                        if (!string.IsNullOrWhiteSpace(lines[i])) report.AppendLine(SanitizeLogLine(lines[i]));
                }
            }
            catch (FileNotFoundException) { report.AppendLine("[missing]"); }
            catch (DirectoryNotFoundException) { report.AppendLine("[missing]"); }
            catch (IOException) { report.AppendLine("[read failed]"); }
            catch (UnauthorizedAccessException) { report.AppendLine("[access denied]"); }
        }
    }
}
