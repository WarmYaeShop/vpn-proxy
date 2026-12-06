// VPN Proxy: включает и выключает ProxyBridge, которая пускает Эпик и Геншин через прокси.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("VPN Proxy")]
[assembly: System.Reflection.AssemblyProduct("VPN Proxy")]
[assembly: System.Reflection.AssemblyVersion("1.64.9.0")]

namespace EpicUA
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
#if CONFIGTEST
            var st = Settings.Load();
            var list = Subscription.Parse(File.ReadAllText(Subscription.CachePath, Encoding.UTF8));
            string mode = args.Length > 1 ? args[1] : "";
            st.VpnEpic = mode.Contains("e");
            st.VpnGenshin = mode.Contains("g");
            st.VpnYouTube = mode.Contains("y");
            st.SaveTraffic = !mode.Contains("x");
            Core.Start(st, mode.Contains("n") ? null : (list.FirstOrDefault(x => x.Name == st.VpnServer) ?? list.FirstOrDefault(x => x.Name.Contains("Германия 2")) ?? list.FirstOrDefault()));
            Thread.Sleep(1200);
            Core.Stop();
            Bridge.WriteProfile(st, true);
            File.WriteAllText(args[0], "ok");
#elif PINGTEST
            var list = Subscription.Parse(File.ReadAllText(Subscription.CachePath, Encoding.UTF8));
            var sw = Stopwatch.StartNew();
            Core.Ping(list);
            var lines = list.Select(x => x.Name + " : " + x.Ping).ToList();
            lines.Add("servers: " + list.Count + ", total ms: " + sw.ElapsedMilliseconds);
            File.WriteAllLines(args[0], lines, new UTF8Encoding(false));
#elif PREVIEW
            Preview.Run(args);
#else
            bool created;
            using (var mutex = new Mutex(true, "Local\\EpicUA_single_instance", out created))
            {
                // After an update the old copy may still be closing, so give it a few seconds to let go.
                if (!created && args.Contains("--after-update"))
                {
                    try { created = mutex.WaitOne(15000); } catch (AbandonedMutexException) { created = true; }
                }
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                if (!License.Activate()) return;
                try
                {
                    UpgradeSafety162.RequireClosedGameForMigration(Settings.Load().ChainVer);
                    LoginBridge161.EnsureHost();
                    LoginBridge161.CheckDependencies();
                    if (!BundledCore.IsCurrent(Core.Exe))
                    {
                        if (Core.Running && (Procs.Any("GenshinImpact") || Procs.Any("launcher_epic")))
                            throw new Exception("Для обновления VPN-ядра закрой игру и снова открой VPN Proxy.");
                        Bridge.Stop();
                        Core.Stop();
                        BundledCore.Install(Core.Exe);
                    }
                }
                catch (Exception ex) { MessageBox.Show("Не удалось подготовить VPN: " + ex.Message, "VPN Proxy"); return; }
                Application.Run(new MainForm());
            }
#endif
        }
    }

    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(13, 18, 28);
        public static readonly Color Card = Color.FromArgb(22, 30, 44);
        public static readonly Color CardBorder = Color.FromArgb(43, 56, 77);
        public static readonly Color Text = Color.FromArgb(240, 240, 246);
        public static readonly Color Muted = Color.FromArgb(155, 171, 194);
        public static readonly Color Accent = Color.FromArgb(76, 145, 255);
        public static readonly Color Accent2 = Color.FromArgb(106, 111, 245);
        public static readonly Color Good = Color.FromArgb(48, 209, 88);
        public static readonly Color Warn = Color.FromArgb(255, 184, 77);
        public static readonly Color Bad = Color.FromArgb(255, 99, 99);

        public static Font F(float size, bool semibold = false)
        {
            return new Font(semibold ? "Segoe UI Semibold" : "Segoe UI", size);
        }

        public static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void DarkTitle(IntPtr handle)
        {
            try
            {
                int on = 1;
                DwmSetWindowAttribute(handle, 20, ref on, 4);
                int caption = ColorTranslator.ToWin32(Bg);
                DwmSetWindowAttribute(handle, 35, ref caption, 4);
            }
            catch { }
        }
    }

    class Settings
    {
        public string Host = "", HostIp = "", User = "", Pass = "";
        public int Port;
        public bool GearUpPaused;
        public bool PauseGearUp = true;
        public string SubUrl = "", SubTitle = "", SubInfo = "", VpnServer = "";
        public bool VpnAll, VpnChatGpt;
        public List<CustomAppRule> CustomRules = new List<CustomAppRule>();
        public string CustomRulesError = "";
        public bool VpnEpic, VpnGenshin, VpnYouTube, VpnDiscord, VpnTelegram, VpnCode, VpnChrome, VpnChromeEpic, VpnRoblox;
        public bool ChromeTwitchDirect;
        // The big button: Epic goes through the proxy. The app lanes keep running while it is off.
        public bool EpicOn = true;
        // App version that last started ProxyBridge and the core; a newer app restarts them once to apply its rules.
        public string ChainVer = "";
        public bool AutoServer = true;
        public long SubUpdated;
        // Legacy page-connection estimate retained only for reading historical records.
        public string PayDay = "";
        public int PayCount;
        public long TrafToday;
        public bool PayOnly = true;
        public bool EpicApiVpn;
        public bool HoyoApiProxy;
        public string HoyoSdkDirectIp = "";
        public bool GenshinCaptureEnabled { get { return VpnGenshin; } }
        public bool AutoIp;
        // Route the Epic checkout page through the static proxy (stable UA IP) instead of the rotating pool.
        public bool PayStatic = true;
        public string PayHost = "", PayUser = "", PayPass = "";
        public int PayPort;
        public bool HasPay { get { return PayHost.Length > 0 && PayPort > 0; } }
        public bool SaveTraffic = true;

        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EpicUA"); }
        }

        static string FilePath { get { return Path.Combine(Dir, "settings.ini"); } }

        public bool HasProxy { get { return HostIp.Length > 0 && Port > 0; } }

        public Settings Snapshot() { var copy = (Settings)MemberwiseClone(); copy.CustomRules = CustomApps.Snapshot(CustomRules); return copy; }

        public static Settings Load()
        {
            var s = new Settings();
            try { s.CustomRules = CustomApps.Load(); } catch (Exception ex) { s.CustomRulesError = ex.Message; }
            Directory.CreateDirectory(Dir);
            if (!File.Exists(FilePath)) return s;
            bool legacyAutoLogin = false;
            foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                if (k == "host") s.Host = v;
                else if (k == "hostIp") s.HostIp = v;
                else if (k == "port") int.TryParse(v, out s.Port);
                else if (k == "user") s.User = v;
                else if (k == "pass") s.Pass = v;
                else if (k == "gearupPaused") s.GearUpPaused = v == "1";
                else if (k == "pauseGearup") s.PauseGearUp = v != "0";
                else if (k == "subUrl") s.SubUrl = v;
                else if (k == "subTitle") s.SubTitle = v;
                else if (k == "subInfo") s.SubInfo = v;
                else if (k == "vpnServer") s.VpnServer = v;
                else if (k == "vpnOn" || k == "vpnEpic") s.VpnEpic = v == "1";
                else if (k == "vpnAll") s.VpnAll = v == "1";
                else if (k == "vpnGenshin") s.VpnGenshin = v == "1";
                else if (k == "vpnYouTube") s.VpnYouTube = v == "1";
                else if (k == "vpnDiscord") s.VpnDiscord = v == "1";
                else if (k == "vpnTelegram") s.VpnTelegram = v == "1";
                else if (k == "vpnCode") s.VpnCode = v == "1";
                else if (k == "vpnChrome") s.VpnChrome = v == "1";
                else if (k == "chromeTwitchDirect") s.ChromeTwitchDirect = v == "1";
                else if (k == "vpnChromeEpic") s.VpnChromeEpic = v == "1";
                else if (k == "vpnRoblox") s.VpnRoblox = v == "1";
                else if (k == "vpnChatGpt") s.VpnChatGpt = v == "1";
                else if (k == "epicOn") s.EpicOn = v == "1";
                else if (k == "chainVer") s.ChainVer = v;
                else if (k == "autoServer") s.AutoServer = v == "1";
                else if (k == "subUpdated") long.TryParse(v, out s.SubUpdated);
                else if (k == "payDay") s.PayDay = v;
                else if (k == "payCount") int.TryParse(v, out s.PayCount);
                else if (k == "trafToday") long.TryParse(v, out s.TrafToday);
                else if (k == "payOnly") s.PayOnly = v != "0";
                else if (k == "epicApiVpn") s.EpicApiVpn = v == "1";
                else if (k == "hoyoApiProxy") s.HoyoApiProxy = v == "1";
                else if (k == "hoyoSdkDirectIp" && SdkAddressCache163.PublicV4(v)) s.HoyoSdkDirectIp = v;
                else if (k == "autoGenshinLogin") legacyAutoLogin = v == "1";
                else if (k == "autoIp") s.AutoIp = v == "1";
                else if (k == "payStatic") s.PayStatic = v == "1";
                else if (k == "payHost") s.PayHost = v;
                else if (k == "payPort") int.TryParse(v, out s.PayPort);
                else if (k == "payUser") s.PayUser = v;
                else if (k == "payPass") s.PayPass = v;
                else if (k == "saveTraffic") s.SaveTraffic = v != "0";
            }
            UpgradeSafety162.MigrateLogin(s, legacyAutoLogin);
            return s;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllLines(FilePath, new[]
            {
                "host=" + Host, "hostIp=" + HostIp, "port=" + Port, "user=" + User, "pass=" + Pass,
                "gearupPaused=" + (GearUpPaused ? "1" : "0"), "pauseGearup=" + (PauseGearUp ? "1" : "0"),
                "subUrl=" + SubUrl, "subTitle=" + SubTitle, "subInfo=" + SubInfo, "vpnServer=" + VpnServer, "vpnEpic=" + (VpnEpic ? "1" : "0"), "vpnAll=" + (VpnAll ? "1" : "0"), "vpnGenshin=" + (VpnGenshin ? "1" : "0"), "vpnYouTube=" + (VpnYouTube ? "1" : "0"), "vpnDiscord=" + (VpnDiscord ? "1" : "0"), "vpnTelegram=" + (VpnTelegram ? "1" : "0"), "vpnCode=" + (VpnCode ? "1" : "0"), "vpnChrome=" + (VpnChrome ? "1" : "0"), "vpnChromeEpic=" + (VpnChromeEpic ? "1" : "0"), "vpnRoblox=" + (VpnRoblox ? "1" : "0"), "vpnChatGpt=" + (VpnChatGpt ? "1" : "0"), "epicOn=" + (EpicOn ? "1" : "0"), "chainVer=" + ChainVer, "autoServer=" + (AutoServer ? "1" : "0"), "subUpdated=" + SubUpdated, "payDay=" + PayDay, "payCount=" + PayCount, "trafToday=" + TrafToday, "payOnly=" + (PayOnly ? "1" : "0"), "autoIp=" + (AutoIp ? "1" : "0"), "payStatic=" + (PayStatic ? "1" : "0"),
                "saveTraffic=" + (SaveTraffic ? "1" : "0"),
                "chromeTwitchDirect=" + (ChromeTwitchDirect ? "1" : "0"),
                "epicApiVpn=" + (EpicApiVpn ? "1" : "0"),
                "hoyoApiProxy=" + (HoyoApiProxy ? "1" : "0"),
                "hoyoSdkDirectIp=" + HoyoSdkDirectIp,
                "autoGenshinLogin=0",
                "payHost=" + PayHost, "payPort=" + PayPort, "payUser=" + PayUser, "payPass=" + PayPass
            }, new UTF8Encoding(false));
        }
    }

    static class Bridge
    {
        public static string CliPath { get { return LoginBridge161.HostPath; } }

        static readonly string[] EpicProcs =
        {
            "EpicGamesLauncher.exe", "EpicWebHelper.exe", "EOSOverlayRenderer-Win64-Shipping.exe",
            "EpicOnlineServicesUserHelper.exe", "EpicOnlineServices.exe", "EpicOnlineServicesInstallHelper.exe",
            "EOSBootStrapper.exe"
        };

        // Browsers are captured only for YouTube; the core sends every other site straight out.
        static readonly string[] Browsers = { "chrome.exe", "msedge.exe", "firefox.exe", "browser.exe", "opera.exe" };
        // Discord updates itself through Update.exe; that name is too common to match without the full path.
        static string DiscordProcs
        {
            get { return "Discord.exe; " + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord", "Update.exe"); }
        }
        const string TelegramProcs = "Telegram.exe";
        const string CodeProcs = "Code.exe; codex.exe";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access,
            FileShare share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
            StringBuilder path, uint length, uint flags);

        static string PhysicalPackageFolder(string path)
        {
            // A Store package moved to another drive can still be registered under a junction on C:.
            using (var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, IntPtr.Zero))
            {
                if (handle.IsInvalid) return path;
                var buffer = new StringBuilder(512);
                uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0 || length >= buffer.Capacity) return path;
                string result = buffer.ToString();
                if (result.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + result.Substring(8);
                return result.StartsWith(@"\\?\", StringComparison.Ordinal) ? result.Substring(4) : result;
            }
        }

        static string ChatGptProcs
        {
            get
            {
                var names = new List<string> { "ChatGPT.exe" };
                try
                {
                    var packages = new List<string>();
                    using (var registry = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                    {
                        if (registry != null)
                            foreach (string name in registry.GetSubKeyNames().Where(x => x.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)))
                                using (var entry = registry.OpenSubKey(name))
                                {
                                    string folder = entry == null ? null : entry.GetValue("PackageRootFolder") as string;
                                    if (!string.IsNullOrEmpty(folder)) packages.Add(folder);
                                }
                    }
                    var roots = packages.SelectMany(p => new[] { p, PhysicalPackageFolder(p) }).Distinct(StringComparer.OrdinalIgnoreCase);
                    foreach (string package in roots)
                    {
                        string app = Path.Combine(package, "app");
                        foreach (string relative in new[] { "Codex.exe", @"resources\codex.exe", @"resources\codex-code-mode-host.exe", @"resources\codex-command-runner.exe", @"resources\cua_node\bin\node.exe", @"resources\cua_node\bin\node_repl.exe" })
                        {
                            string file = Path.Combine(app, relative);
                            if (File.Exists(file)) names.Add(file);
                        }
                    }
                }
                catch { } // The primary process rule also works before Store installation finishes.
                return string.Join("; ", names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            }
        }
        const string RobloxProcs = "RobloxPlayerBeta.exe; RobloxStudioBeta.exe";

        static string LocalConfig(int id, int port)
        {
            return "{ \"Id\": " + id + ", \"Type\": \"socks5\", \"Host\": \"127.0.0.1\", \"Port\": \"" + port + "\", \"Username\": \"\", \"Password\": \"\" }";
        }

        // api.epicgames.dev sits behind Cloudflare; the two known addresses plus whatever it resolves to right now.
        static readonly string[] EpicApiFallback = { "104.18.124.108", "104.18.125.108" };
        static string EpicApiHosts()
        {
            var ips = new List<string>(EpicApiFallback);
            try
            {
                foreach (var a in Dns.GetHostAddresses("api.epicgames.dev"))
                    if (a.AddressFamily == AddressFamily.InterNetwork && !ips.Contains(a.ToString())) ips.Add(a.ToString());
            }
            catch { }
            return string.Join(";", ips.ToArray());
        }

        static string Rule(string procs, string ports, string proto, string action, int config, string hosts = "*")
        {
            return "{ \"ProcessName\": " + J(procs) + ", \"TargetHosts\": \"" + hosts + "\", \"TargetPorts\": \"" + ports + "\", \"Protocol\": \"" + proto +
                   "\", \"Action\": \"" + action + "\", \"IsEnabled\": true, \"ProxyConfigId\": " + config + " }";
        }

        public static string GenshinWebProcesses()
        {
            var names = new List<string> { "GenshinImpact.exe" };
            var folders = new List<string>();
            string installed = MainForm.GenshinDir();
            if (!string.IsNullOrEmpty(installed)) folders.Add(Path.Combine(installed, @"games\Genshin Impact game"));
            foreach (var process in Process.GetProcessesByName("GenshinImpact"))
            {
                try { folders.Add(Path.GetDirectoryName(process.MainModule.FileName)); } catch { }
                finally { process.Dispose(); }
            }
            foreach (string folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string browser = Path.Combine(folder, @"GenshinImpact_Data\Plugins\ZFGameBrowser.exe");
                if (File.Exists(browser)) names.Add(browser);
            }
            return string.Join("; ", names);
        }

        public static string ProfilePath { get { return Path.Combine(Settings.Dir, "epic-ua.pbprofile"); } }
        public static string LogPath { get { return Path.Combine(Settings.Dir, "log.txt"); } }
        public static bool Installed { get { return BundledBridge162.Available; } }
        public static bool Running { get { return Procs.Any("ProxyBridge_CLI"); } }

        static string J(string v)
        {
            return "\"" + (v ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        // Port 5222 (Epic chat) is left out on purpose: residential proxies refuse it.
        // QUIC is blocked so the launcher falls back to TCP, which goes through the proxy.
        // Two lanes: Epic (payment) goes to the core's Epic port, Genshin (account login) to its own port,
        // Broad login capture is switchable; narrow Epic and HoYo SDK HTTPS lanes remain independent.
        public static void WriteProfile(Settings s, bool viaCore)
        {
            File.WriteAllText(ProfilePath, CompatibleProfile(CreateProfile(s, viaCore)), new UTF8Encoding(false));
        }

        public static string CreateProfile(Settings s, bool viaCore)
        {
            return BuildProfile(s, viaCore, null, null);
        }

        // Routing-only changes retain the addresses already installed in the native engine.
        // DNS refresh belongs to an explicit profile rebuild, never to an on/off route switch.
        public static string CreateProfileForRouting(Settings s, string current)
        {
            var rules = Json.Arr(Json.Parse(current), "ProxyRules");
            // The unmarked Epic HTTPS rule is present in existing native profiles too.
            var epic = rules.Where(r => Json.Str(r, "ProcessName") == "GenshinImpact.exe" && Json.Str(r, "TargetPorts") == "443" &&
                Json.Str(r, "Protocol") == "TCP" && Json.Str(r, "Action") == "PROXY" && Json.Str(r, "ProxyConfigId") == "2" &&
                Json.Str(r, "IsEnabled") == "True" && Json.Str(r, "GenshinLoginRule") != "True" && Json.Str(r, "HoyoSdkRule") != "True").ToArray();
            if (epic.Length != 1) throw new InvalidOperationException("Не удалось определить действующее правило Epic API.");
            string epicHosts = Json.Str(epic[0], "TargetHosts");
            var addresses = epicHosts.Split(';');
            if (!addresses.Take(EpicApiFallback.Length).SequenceEqual(EpicApiFallback) || !addresses.All(IsCanonicalIPv4))
                throw new InvalidOperationException("Некорректные адреса Epic API в профиле.");
            var sdk = rules.Where(r => Json.Str(r, "HoyoSdkRule") == "True").ToArray();
            if (sdk.Length > 1) throw new InvalidOperationException("Повторное правило HoYo SDK в профиле.");
            if (sdk.Length == 1 && (Json.Str(sdk[0], "ProcessName") != "GenshinImpact.exe" || Json.Str(sdk[0], "TargetPorts") != "443" ||
                Json.Str(sdk[0], "Protocol") != "TCP" || Json.Str(sdk[0], "Action") != "PROXY" || Json.Str(sdk[0], "ProxyConfigId") != "2" ||
                Json.Str(sdk[0], "IsEnabled") != "True" || Json.Str(sdk[0], "GenshinLoginRule") == "True"))
                throw new InvalidOperationException("Изменено правило HoYo SDK в профиле.");
            string hosts = sdk.Length == 0 ? "" : Json.Str(sdk[0], "TargetHosts");
            if (sdk.Length > 0 && (hosts.Length == 0 || hosts.Split(';').Length > 32 || !hosts.Split(';').All(SdkAddressCache163.PublicV4)))
                throw new InvalidOperationException("Некорректные адреса HoYo SDK в профиле.");
            return BuildProfile(s, true, hosts, epicHosts);
        }

        static bool IsCanonicalIPv4(string value)
        {
            IPAddress address;
            return IPAddress.TryParse(value, out address) && address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == value;
        }

        static string BuildProfile(Settings s, bool viaCore, string sdkHostsOverride, string epicHostsOverride)
        {
            if (s.VpnAll && !viaCore) throw new InvalidOperationException("Для режима всего ПК требуется VPN-ядро.");
            string epic = string.Join("; ", EpicProcs);
            var sb = new StringBuilder();
            sb.Append("{\n  \"Version\": \"1.0\",\n  \"LocalhostViaProxy\": false,\n  \"IsTrafficLoggingEnabled\": true,\n");
            sb.Append("  \"GenshinDomainLogin\": true,\n");
            string host = viaCore ? "127.0.0.1" : s.HostIp, user = viaCore ? "" : s.User, pass = viaCore ? "" : s.Pass;
            int port = viaCore ? Core.Port : s.Port;
            // Genshin goes to its own core port for the login lane and, with the big button on, for its in-game Epic shop.
            bool genshin = viaCore && s.VpnGenshin, discord = viaCore && s.VpnDiscord, telegram = viaCore && s.VpnTelegram, vscode = viaCore && s.VpnCode, chromeFull = viaCore && (s.VpnChrome || s.VpnChromeEpic), roblox = viaCore && s.VpnRoblox, chatgpt = viaCore && s.VpnChatGpt;
            sb.Append("  \"ProxyConfigs\": [ { \"Id\": 1, \"Type\": \"socks5\", \"Host\": " + J(host) + ", \"Port\": \"" + port +
                      "\", \"Username\": " + J(user) + ", \"Password\": " + J(pass) + " }");
            // launcher_epic.exe (the Epic build's wrapper for Genshin and Star Rail) signs the game into Epic through
            // api.epicgames.dev, which the home connection often cannot reach. The gen port sends only Epic's hosts to the VPN.
            bool wrapper = viaCore;
            if (genshin || wrapper) sb.Append(", " + LocalConfig(2, Core.GenPort));
            if (viaCore) sb.Append(", " + LocalConfig(15, Core.LoginPort));
            bool browserLane = viaCore && (s.VpnYouTube || s.VpnCode);
            if (browserLane) sb.Append(", " + LocalConfig(4, Core.YtPort));
            if (discord) sb.Append(", " + LocalConfig(5, Core.DcPort));
            if (telegram) sb.Append(", " + LocalConfig(6, Core.TgPort));
            if (vscode) sb.Append(", " + LocalConfig(7, Core.CodePort));
            if (chromeFull) sb.Append(", " + LocalConfig(8, Core.ChromePort));
            if (roblox) sb.Append(", " + LocalConfig(9, Core.RobloxPort));
            if (chatgpt) sb.Append(", " + LocalConfig(12, Core.ChatGptPort));
            if (s.VpnAll) sb.Append(", " + LocalConfig(11, Core.AllPort));
            if (s.CustomRules.Any(r => r.Mode == "vpn")) sb.Append(", " + LocalConfig(13, Core.CustomVpnPort));
            if (s.CustomRules.Any(r => r.Mode == "proxy")) sb.Append(", " + LocalConfig(14, Core.CustomProxyPort));
            sb.Append(" ],\n");
            var rules = new List<string>();
            foreach (var custom in s.CustomRules.Where(r => r.Mode == "direct"))
                foreach (string protocol in new[] { "TCP", "UDP" }) rules.Add(Rule(custom.Path, "*", protocol, "DIRECT", 1));
            // Global mode takes precedence over per-app/payment lanes, without changing their settings.
            if (s.VpnAll)
            {
                foreach (string protocol in new[] { "TCP", "UDP" })
                {
                    rules.Add(Rule(Core.PingExe, "*", protocol, "DIRECT", 11));
                    rules.Add(Rule("vpnproxy-core.exe; ProxyBridge_CLI.exe; ProxyBridge.exe; xray.exe; sing-box.exe; " + GearUp.BypassProcesses(), "*", protocol, "DIRECT", 11));
                    rules.Add(Rule("*", "*", protocol, "DIRECT", 11, "127.0.0.0/8;10.0.0.0/8;172.16.0.0/12;192.168.0.0/16;169.254.0.0/16;224.0.0.0/4;255.255.255.255;::1;fc00::/7;fe80::/10;ff00::/8"));
                    rules.Add(Rule("*", "*", protocol, "PROXY", 11));
                }
            }
            foreach (var custom in s.CustomRules.Where(r => r.Mode != "direct"))
            {
                int id = custom.Mode == "vpn" ? 13 : 14;
                rules.Add(Rule(custom.Path, "*", "TCP", "PROXY", id));
                rules.Add(Rule(custom.Path, "*", "UDP", "BLOCK", id));
            }
            // Persistent capture allows the core to switch Epic routes without dropping other apps.
            if (viaCore || s.EpicOn)
            {
                rules.Add(Rule(epic, "80;443;8443", "TCP", "PROXY", 1));
                rules.Add(Rule(epic, "443", "UDP", "BLOCK", 1));
            }
            if (wrapper)
            {
                rules.Add(Rule("launcher_epic.exe; HYP.exe; HYPHelper.exe; HYPWorker.exe", "80;443", "TCP", "PROXY", 2));
                // The game itself also signs in to Epic. Only its connections to Epic's sign-in server are taken,
                // so core restarts never cut the game's own servers (that used to crash it).
                rules.Add(Rule("GenshinImpact.exe", "443", "TCP", "PROXY", 2, epicHostsOverride ?? EpicApiHosts()));
                // Keep SDK reachability after login auto-OFF, without capturing game UDP or other apps.
                // Always prepare this narrow lane: the HoyoApiProxy switch changes core routes live.
                // Hosts sharing these IPs still use the existing domain-specific routing/fallback.
                string sdkHosts = s.VpnAll ? "" : (sdkHostsOverride ?? SdkCapture163.Hosts());
                if (sdkHosts.Length > 0) {
                    var sdkRule = (Dictionary<string, object>)Json.Parse(Rule("GenshinImpact.exe", "443", "TCP", "PROXY", 2, sdkHosts));
                    sdkRule["HoyoSdkRule"] = true;
                    rules.Add(Json.Write(sdkRule));
                }
            }
            if (viaCore)
            {
                // Keep SDK and Epic capture ahead of the local HTTPS hostname filter.
                var login = (Dictionary<string, object>)Json.Parse(Rule(GenshinWebProcesses(), "443", "TCP", "PROXY", 15));
                login["GenshinLoginRule"] = true;
                login["IsEnabled"] = s.VpnGenshin;
                rules.Add(Json.Write(login));
            }
            // Whole Chrome through the VPN. Emitted before the YouTube lane so chrome.exe matches this rule first.
            if (chromeFull)
            {
                rules.Add(Rule("chrome.exe", "80;443", "TCP", "PROXY", 8));
                rules.Add(Rule("chrome.exe", "443", "UDP", "BLOCK", 8));
            }
            if (browserLane)
            {
                // QUIC is blocked so YouTube falls back to TCP, which is what gets captured.
                string browsers = string.Join("; ", Browsers);
                rules.Add(Rule(browsers, "80;443", "TCP", "PROXY", 4));
                rules.Add(Rule(browsers, "443", "UDP", "BLOCK", 4));
            }
            // Discord voice and Telegram calls are UDP, so both protocols go to the core, which carries UDP through the VPN.
            if (discord)
            {
                rules.Add(Rule(DiscordProcs, "*", "TCP", "PROXY", 5));
                rules.Add(Rule(DiscordProcs, "*", "UDP", "PROXY", 5));
            }
            if (telegram)
            {
                rules.Add(Rule(TelegramProcs, "*", "TCP", "PROXY", 6));
                rules.Add(Rule(TelegramProcs, "*", "UDP", "PROXY", 6));
            }
            if (roblox)
            {
                rules.Add(Rule(RobloxProcs, "*", "TCP", "PROXY", 9));
                rules.Add(Rule(RobloxProcs, "*", "UDP", "PROXY", 9));
            }
            if (chatgpt)
            {
                string processes = ChatGptProcs;
                rules.Add(Rule(processes, "*", "TCP", "PROXY", 12));
                rules.Add(Rule(processes, "*", "UDP", "PROXY", 12));
            }
            if (vscode)
            {
                rules.Add(Rule(CodeProcs, "80;443", "TCP", "PROXY", 7));
                // Electron can try QUIC; blocking it keeps everything on TCP, which is what gets captured.
                rules.Add(Rule(CodeProcs, "443", "UDP", "BLOCK", 7));
            }

            sb.Append("  \"ProxyRules\": [" + string.Join(",", rules.Select(r => "\n    " + r).ToArray()) + "\n  ]\n}\n");
            return sb.ToString();
        }

        // ProxyBridge 4.0 CLI has a 256-byte process field. Split only on complete
        // process boundaries, preserving first-match order and never truncating paths.
        public static string CompatibleProfile(string json)
        {
            var profile = (Dictionary<string, object>)Json.Parse(json);
            var expanded = new List<object>();
            foreach (var item in Json.Arr(profile, "ProxyRules"))
            {
                var rule = (Dictionary<string, object>)item;
                string original = Json.Str(rule, "ProcessName");
                if (Encoding.UTF8.GetByteCount(original) <= 254) { expanded.Add(rule); continue; }
                foreach (string entry in original.Split(';'))
                {
                    string process = entry.Trim();
                    if (process.Length == 0) continue;
                    if (Encoding.UTF8.GetByteCount(process) > 254)
                        throw new InvalidOperationException("Путь приложения слишком длинный для установленного ProxyBridge: " + process);
                    var copy = new Dictionary<string, object>(rule);
                    copy["ProcessName"] = process;
                    expanded.Add(copy);
                }
            }
            if (expanded.Count > 256) throw new InvalidOperationException("Слишком много правил ProxyBridge.");
            profile["ProxyRules"] = expanded.ToArray();
            return Json.Write(profile);
        }

        static string nativeStartError = "";
        static readonly object logGate = new object();
        static void AppendLog(string message)
        {
            if (message == null) return;
            if (message.Contains("Failed to open WinDivert")) nativeStartError = message;
            lock (logGate)
            {
                try { File.AppendAllText(LogPath, message + Environment.NewLine, new UTF8Encoding(false)); }
                catch { }
            }
        }

        public static void Start(Settings s, bool viaCore)
        {
            StartPrepared(CompatibleProfile(CreateProfile(s, viaCore)));
        }

        public static void StartPrepared(string profile)
        {
            LoginBridge161.EnsureHost();
            Stop();
            File.WriteAllText(ProfilePath, profile, new UTF8Encoding(false));
            lock (logGate)
            {
                try
                {
                    if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 8 * 1024 * 1024)
                        File.Move(LogPath, Path.Combine(Settings.Dir, "bridge-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".log"));
                }
                catch { }
            }
            nativeStartError = "";
            AppendLog(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ===== запуск ProxyBridge =====");
            var psi = new ProcessStartInfo(CliPath, "--profile \"" + ProfilePath + "\" --verbose 1");
            psi.WorkingDirectory = Path.GetDirectoryName(CliPath);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            var process = new Process { StartInfo = psi };
            process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs e) { AppendLog(e.Data); };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e) { AppendLog(e.Data); };
            try
            {
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                int pid = process.Id;
                NetMon.Note("ProxyBridge запущен: PID=" + pid);
                // Keep ownership until exit; unexpected native crashes retain their exit code.
                Task.Run(() => {
                    try { process.WaitForExit(); AppendLog(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") +
                        " ProxyBridge PID=" + pid + " exit=0x" + unchecked((uint)process.ExitCode).ToString("X8")); }
                    catch { }
                    finally { process.Dispose(); }
                });
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 4000)
                {
                    using (var child = Process.GetProcessById(pid))
                        if (child.HasExited) throw new InvalidOperationException("ProxyBridge завершился при запуске. " + LogTail(12));
                    Thread.Sleep(200);
                }
                if (!TcpTable.Read().Any(c => c.Pid == pid && c.State == 2 && c.LocalPort == 34010))
                {
                    Stop();
                    throw new InvalidOperationException("ProxyBridge не открыл порт перехвата 34010. " + LogTail(12));
                }
                NetMon.Note("ProxyBridge готов: PID=" + pid + ", порт=34010");
            }
            catch (Exception ex)
            {
                Thread.Sleep(200); // allow async stderr to preserve the native failure
                string detail = nativeStartError;
                if (detail.Contains("2150760458"))
                    detail = "Сетевой фильтр Windows занят: WinDivert 0x8032000A (FWP_E_IN_USE). Повторные попытки ограничены; конфликт фильтров требует отдельной проверки.";
                if (detail.Length == 0) detail = ex.Message;
                NetMon.Note("Ошибка запуска ProxyBridge: " + detail);
                throw new InvalidOperationException(detail, ex);
            }
        }

        public static void Stop()
        {
            foreach (var p in Process.GetProcessesByName("ProxyBridge_CLI"))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
                p.Dispose();
            }
        }

        public static DateTime? StartedAt()
        {
            DateTime? t = null;
            foreach (var p in Process.GetProcessesByName("ProxyBridge_CLI"))
            {
                try { if (t == null || p.StartTime < t.Value) t = p.StartTime; } catch { }
                p.Dispose();
            }
            return t;
        }

        public static string LogTail(int lines)
        {
            try
            {
                using (var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    var all = sr.ReadToEnd().Replace("\r", "").Split('\n');
                    return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)).ToArray()).Trim();
                }
            }
            catch { return ""; }
        }
    }

    static class Procs
    {
        public static bool Any(params string[] names)
        {
            foreach (var n in names)
            {
                var ps = Process.GetProcessesByName(n);
                bool any = ps.Length > 0;
                foreach (var p in ps) p.Dispose();
                if (any) return true;
            }
            return false;
        }

        public static void Kill(params string[] names)
        {
            foreach (var n in names)
                foreach (var p in Process.GetProcessesByName(n))
                {
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                    p.Dispose();
                }
        }
    }

    // GearUP Booster grabs Epic's traffic for itself, so it is paused while the proxy is on.
    static class GearUp
    {
        static readonly string[] Names = { "gearup_booster", "gearup_ball", "gearup_render" };

        public static bool Running { get { return Procs.Any(Names); } }

        public static void Close() { Procs.Kill(Names); }

        static readonly string[] EpicNames =
        {
            "EpicGamesLauncher", "EpicWebHelper", "EOSOverlayRenderer-Win64-Shipping", "EpicOnlineServicesUserHelper"
        };

        static HashSet<int> Pids(IEnumerable<string> names)
        {
            var set = new HashSet<int>();
            foreach (var n in names)
                foreach (var p in Process.GetProcessesByName(n))
                {
                    set.Add(p.Id);
                    p.Dispose();
                }
            return set;
        }

        // GearUP sends boosted apps to its own local listener, so an Epic connection to one of its ports means Epic is boosted.
        public static bool GrabsEpic()
        {
            var gear = Pids(Names);
            if (gear.Count == 0) return false;
            var epic = Pids(EpicNames);
            if (epic.Count == 0) return false;
            var table = TcpTable.Read();
            var gearPorts = new HashSet<int>(table.Where(c => c.State == 2 && gear.Contains(c.Pid)).Select(c => c.LocalPort));
            var mine = new HashSet<uint>(table.Select(c => c.Local));
            return table.Any(c => c.State == 5 && epic.Contains(c.Pid) && gearPorts.Contains(c.RemotePort) &&
                                  (mine.Contains(c.Remote) || (c.Remote & 0xFF) == 127));
        }

        static string FromUninstallKey(RegistryKey hive, string path)
        {
            using (var root = hive.OpenSubKey(path))
            {
                if (root == null) return null;
                foreach (var name in root.GetSubKeyNames())
                    using (var sub = root.OpenSubKey(name))
                    {
                        if (sub == null) continue;
                        var display = sub.GetValue("DisplayName") as string;
                        var icon = sub.GetValue("DisplayIcon") as string;
                        if (display == null || icon == null || display.IndexOf("GearUP", StringComparison.OrdinalIgnoreCase) < 0) continue;
                        icon = icon.Trim().Trim('"');
                        int comma = icon.LastIndexOf(',');
                        if (!File.Exists(icon) && comma > 0) icon = icon.Substring(0, comma).Trim('"');
                        if (File.Exists(icon)) return icon;
                    }
            }
            return null;
        }

        public static string BypassProcesses()
        {
            var names = new List<string> { "gearup_booster.exe", "gearup_ball.exe", "gearup_render.exe" };
            try
            {
                string launcher = LauncherPath();
                if (!string.IsNullOrEmpty(launcher) && File.Exists(launcher))
                {
                    names.Add(launcher);
                    string root = Path.GetDirectoryName(launcher);
                    foreach (string file in Directory.GetFiles(root, "update.exe", SearchOption.AllDirectories)) names.Add(file);
                }
            }
            catch { }
            return string.Join("; ", names);
        }

        public static string LauncherPath()
        {
            string p = FromUninstallKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
                       ?? FromUninstallKey(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
                       ?? FromUninstallKey(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            const string fallback = @"C:\Program Files (x86)\GearUP\launcher.exe";
            return p ?? (File.Exists(fallback) ? fallback : null);
        }

        // GearUP's launcher asks for admin rights anyway, so starting it from here saves a UAC prompt.
        public static bool Start()
        {
            string path = LauncherPath();
            if (path == null) return false;
            var psi = new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) };
            using (Process.Start(psi)) { }
            return true;
        }
    }

    static class Json
    {
        static readonly JavaScriptSerializer js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };

        public static object Parse(string text) { return js.DeserializeObject(text); }
        public static string Write(object value) { return js.Serialize(value); }

        public static object Get(object o, string key)
        {
            var d = o as Dictionary<string, object>;
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }

        public static string Str(object o, string key)
        {
            var v = Get(o, key);
            return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        public static object[] Arr(object o, string key) { return Get(o, key) as object[]; }

        public static Dictionary<string, object> Obj(params object[] kv)
        {
            var d = new Dictionary<string, object>();
            for (int i = 0; i + 1 < kv.Length; i += 2) d[(string)kv[i]] = kv[i + 1];
            return d;
        }
    }

    class VpnServer
    {
        public string Name = "", Address = "";
        public int Port;
        public Dictionary<string, object> Outbound;
        public VpnGroup Group;
        public Dictionary<string,object> SubscriptionProfile() {
            var profile = Group == null ? Json.Obj("outbounds", new object[] {Outbound}) : new Dictionary<string,object>(Group.Profile);
            profile["remarks"] = Name;
            return profile;
        }
        public int Ping = -2; // -2 not checked, -1 no answer

        public override string ToString() { return Name; }
    }

    static class Subscription
    {
        public static string CachePath { get { return Path.Combine(Settings.Dir, "subscription.txt"); } }

        public static string LocalPath { get { return Path.Combine(Settings.Dir, "local-servers.json"); } }

        public static List<VpnServer> MergeLocal(List<VpnServer> remote)
        {
            var local = File.Exists(LocalPath) ? Parse(File.ReadAllText(LocalPath, Encoding.UTF8)) : new List<VpnServer>();
            return remote.Concat(local).GroupBy(x => x.Name, StringComparer.Ordinal).Select(g => g.Last()).ToList();
        }

        public static List<VpnServer> ImportJson(string body)
        {
            var added = Parse(body);
            if (added.Count == 0) throw new Exception("В JSON нет отдельного поддерживаемого сервера.");
            foreach (var server in added)
                if (!server.Name.EndsWith(" [импорт]", StringComparison.Ordinal)) server.Name += " [импорт]";
            var current = File.Exists(LocalPath) ? Parse(File.ReadAllText(LocalPath, Encoding.UTF8)) : new List<VpnServer>();
            var all = current.Concat(added).GroupBy(x => x.Name, StringComparer.Ordinal).Select(g => g.Last()).ToList();
            var saved = all.Select(x => x.SubscriptionProfile()).ToArray();
            Directory.CreateDirectory(Settings.Dir);
            string temp = LocalPath + ".new";
            File.WriteAllText(temp, Json.Write(saved), new UTF8Encoding(false));
            if (File.Exists(LocalPath)) File.Replace(temp, LocalPath, LocalPath + ".bak");
            else File.Move(temp, LocalPath);
            return added;
        }

        // Stable per-PC id: panels with a device limit (Remnawave) only hand out real servers to clients that send one.
        public static string Hwid()
        {
            string guid = "";
            try
            {
                using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                    if (key != null) guid = key.GetValue("MachineGuid") as string ?? "";
            }
            catch { }
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes("VPNProxy:" + guid));
                return BitConverter.ToString(h).Replace("-", "").ToLowerInvariant().Substring(0, 16);
            }
        }

        public static string Fetch(string url, out string title, out string info)
        {
            return FetchWithTimeout(url, 25000, out title, out info);
        }

        // One deadline covers connection, redirects and the complete (decompressed) body.
        public static string FetchWithTimeout(string url, int timeoutMs, out string title, out string info)
        {
            if (timeoutMs <= 0) throw new ArgumentOutOfRangeException("timeoutMs");
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.UserAgent = "v2rayN/7.0";
            req.Accept = "*/*";
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            req.Headers["x-hwid"] = Hwid();
            req.Headers["x-device-os"] = "Windows";
            req.Headers["x-ver-os"] = Environment.OSVersion.Version.ToString();
            req.Headers["x-device-model"] = "VPN Proxy";
            var elapsed = Stopwatch.StartNew();
            using (var deadline = new System.Threading.Timer(_ => { try { req.Abort(); } catch { } }, null, timeoutMs, System.Threading.Timeout.Infinite))
            {
                try
                {
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        title = DecodeTitle(resp.Headers["Profile-Title"]);
                        info = DescribeUsage(resp.Headers["Subscription-Userinfo"]);
                        var body = new StringBuilder();
                        var buffer = new char[8192];
                        int count;
                        while ((count = sr.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (elapsed.ElapsedMilliseconds >= timeoutMs) throw new TimeoutException();
                            if (body.Length + count > 8 * 1024 * 1024)
                                throw new InvalidDataException("Подписка превышает допустимый размер 8 млн символов.");
                            body.Append(buffer, 0, count);
                        }
                        if (elapsed.ElapsedMilliseconds >= timeoutMs) throw new TimeoutException();
                        return body.ToString();
                    }
                }
                catch (Exception ex)
                {
                    if (elapsed.ElapsedMilliseconds >= timeoutMs || (ex is WebException && ((WebException)ex).Status == WebExceptionStatus.Timeout))
                        throw new TimeoutException("Сервер подписки не завершил ответ за отведённое время. Попробуй обновить позже.");
                    throw;
                }
            }
        }

        static string DecodeTitle(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            if (t.StartsWith("base64:"))
                try { return Encoding.UTF8.GetString(Convert.FromBase64String(t.Substring(7))); } catch { return ""; }
            return t;
        }

        static string DescribeUsage(string header)
        {
            if (string.IsNullOrEmpty(header)) return "";
            long up = 0, down = 0, total = 0, expire = 0;
            foreach (var part in header.Split(';'))
            {
                var kv = part.Split('=');
                if (kv.Length != 2) continue;
                long v;
                long.TryParse(kv[1].Trim(), out v);
                switch (kv[0].Trim().ToLowerInvariant())
                {
                    case "upload": up = v; break;
                    case "download": down = v; break;
                    case "total": total = v; break;
                    case "expire": expire = v; break;
                }
            }
            var ru = new CultureInfo("ru-RU");
            string used = ((up + down) / 1073741824.0).ToString("0.#", ru);
            string text = total > 0 ? used + " из " + (total / 1073741824.0).ToString("0.#", ru) + " ГБ" : used + " ГБ";
            if (expire > 0)
                text += " · до " + new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(expire).ToLocalTime().ToString("dd.MM.yyyy");
            return text;
        }

        public static List<VpnServer> Parse(string body)
        {
            var list = new List<VpnServer>();
            string t = (body ?? "").Trim();
            if (t.StartsWith("[") || t.StartsWith("{"))
            {
                object root;
                try { root = Json.Parse(t); } catch { return list; }
                var configs = root as object[] ?? new object[] { root };
                foreach (var c in configs) AddConfig(list, c);
                return list;
            }
            string text = t;
            if (!t.Contains("://"))
            {
                try
                {
                    string b64 = t.Replace('-', '+').Replace('_', '/').Replace("\r", "").Replace("\n", "");
                    text = Encoding.UTF8.GetString(Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '=')));
                }
                catch { }
            }
            foreach (var line in text.Split('\n'))
            {
                var sv = Links.Parse(line.Trim());
                if (sv != null && sv.Address != "0.0.0.0") list.Add(sv);
            }
            return list;
        }

        static void AddConfig(List<VpnServer> list, object config)
        {
            var outs = Json.Arr(config, "outbounds");
            if (outs == null) return;
            var proxies = outs.Where(o =>
            {
                string p = Json.Str(o, "protocol");
                return p == "vless" || p == "vmess" || p == "trojan" || p == "shadowsocks" || p == "hysteria";
            }).ToList();
            if (proxies.Count != 1)
            {
                if (proxies.Count > 1)
                {
                    var group = VpnGroup.Read(config, proxies);
                    if (group != null) list.Add(new VpnServer { Name = CleanName(Json.Str(config, "remarks")), Group = group });
                }
                return;
            }
            var ob = proxies[0] as Dictionary<string, object>;
            string addr;
            int port;
            if (ob == null || !Endpoint(ob, out addr, out port) || addr == "0.0.0.0") return;
            list.Add(new VpnServer { Name = CleanName(Json.Str(config, "remarks")), Address = addr, Port = port, Outbound = ob });
        }

        internal static bool Endpoint(object ob, out string addr, out int port)
        {
            var st = Json.Get(ob, "settings");
            var items = Json.Arr(st, "vnext") ?? Json.Arr(st, "servers");
            object first = items != null && items.Length > 0 ? items[0] : st;
            addr = Json.Str(first, "address");
            int.TryParse(Json.Str(first, "port"), out port);
            return addr.Length > 0 && port > 0;
        }

        // Flags become country codes ("🇩🇪 Германия" → "DE Германия"), other emoji are dropped.
        public static string CleanName(string s)
        {
            var sb = new StringBuilder();
            s = s ?? "";
            for (int i = 0; i < s.Length; i++)
            {
                int cp = s[i];
                if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                {
                    cp = char.ConvertToUtf32(s[i], s[i + 1]);
                    i++;
                }
                if (cp >= 0x1F1E6 && cp <= 0x1F1FF) { sb.Append((char)('A' + (cp - 0x1F1E6))); continue; }
                if (cp > 0xFFFF || cp == 0xFE0F || cp == 0x200D) continue;
                var cat = char.GetUnicodeCategory((char)cp);
                if (cat == UnicodeCategory.OtherSymbol || cat == UnicodeCategory.ModifierSymbol) continue;
                sb.Append((char)cp);
            }
            string r = Regex.Replace(sb.ToString(), @"^([A-Z]{2})(?=\S)", "$1 ");
            r = Regex.Replace(r, @"\s+", " ").Trim();
            return r.Length > 0 ? r : "Без названия";
        }
    }

    // vless:// and trojan:// share links, for subscriptions that are not Xray JSON.
    static class Links
    {
        public static VpnServer Parse(string link)
        {
            string proto = link.StartsWith("vless://") ? "vless" : link.StartsWith("trojan://") ? "trojan" : null;
            if (proto == null) return null;
            try
            {
                string rest = link.Substring(proto.Length + 3), name = "", query = "";
                int hash = rest.IndexOf('#');
                if (hash >= 0) { name = Uri.UnescapeDataString(rest.Substring(hash + 1)); rest = rest.Substring(0, hash); }
                int q = rest.IndexOf('?');
                if (q >= 0) { query = rest.Substring(q + 1); rest = rest.Substring(0, q); }
                int at = rest.LastIndexOf('@');
                if (at < 0) return null;
                string id = Uri.UnescapeDataString(rest.Substring(0, at));
                string hp = rest.Substring(at + 1).TrimEnd('/');
                int colon = hp.LastIndexOf(':');
                if (colon < 0) return null;
                string host = hp.Substring(0, colon).Trim('[', ']');
                int port = int.Parse(hp.Substring(colon + 1));

                var prm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in query.Split('&'))
                {
                    if (kv.Length == 0) continue;
                    int e = kv.IndexOf('=');
                    prm[e < 0 ? kv : kv.Substring(0, e)] = e < 0 ? "" : Uri.UnescapeDataString(kv.Substring(e + 1).Replace('+', ' '));
                }
                Func<string, string> P = key => { string v; return prm.TryGetValue(key, out v) ? v : ""; };

                string network = P("type") == "" ? "tcp" : P("type") == "splithttp" ? "xhttp" : P("type");
                string security = P("security") == "" ? (proto == "trojan" ? "tls" : "none") : P("security");
                string fp = P("fp") == "" ? "chrome" : P("fp");
                var stream = Json.Obj("network", network, "security", security);
                if (security == "tls")
                {
                    var tls = Json.Obj("serverName", P("sni") == "" ? host : P("sni"), "fingerprint", fp);
                    if (P("alpn") != "") tls["alpn"] = P("alpn").Split(',');
                    // Preserve certificate verification from the share link. Xray 26.x no longer
                    // accepts allowInsecure; a single such outbound also breaks the whole ping batch.
                    // Without a supplied pin, keep normal certificate validation enabled.
                    if (P("pcs") != "") tls["pinnedPeerCertSha256"] = P("pcs");
                    if (P("vcn") != "") tls["verifyPeerCertByName"] = P("vcn");
                    if (P("ech") != "") tls["echConfigList"] = P("ech");
                    stream["tlsSettings"] = tls;
                }
                else if (security == "reality")
                    stream["realitySettings"] = Json.Obj("serverName", P("sni"), "fingerprint", fp, "publicKey", P("pbk"),
                        "shortId", P("sid"), "spiderX", P("spx"));
                if (network == "ws") stream["wsSettings"] = Json.Obj("path", P("path"), "headers", Json.Obj("Host", P("host")));
                else if (network == "grpc") stream["grpcSettings"] = Json.Obj("serviceName", P("serviceName"), "multiMode", P("mode") == "multi");
                else if (network == "xhttp") stream["xhttpSettings"] = Json.Obj("path", P("path"), "host", P("host"), "mode", P("mode") == "" ? "auto" : P("mode"));
                else if (network == "httpupgrade") stream["httpupgradeSettings"] = Json.Obj("path", P("path"), "host", P("host"));
                else if (network == "tcp" && P("headerType") == "http") stream["tcpSettings"] = Json.Obj("header", Json.Obj("type", "http"));

                Dictionary<string, object> settings;
                if (proto == "vless")
                {
                    var user = Json.Obj("id", id, "encryption", P("encryption") == "" ? "none" : P("encryption"));
                    if (P("flow") != "") user["flow"] = P("flow");
                    settings = Json.Obj("vnext", new object[] { Json.Obj("address", host, "port", port, "users", new object[] { user }) });
                }
                else settings = Json.Obj("servers", new object[] { Json.Obj("address", host, "port", port, "password", id) });

                var ob = Json.Obj("tag", "proxy", "protocol", proto, "settings", settings, "streamSettings", stream);
                return new VpnServer { Name = Subscription.CleanName(name), Address = host, Port = port, Outbound = ob };
            }
            catch { return null; }
        }
    }

    // Our own copy of Xray, renamed so it never gets mixed up with the one inside Happ.
    static class Core
    {
        public const int Port = 10909;
        public const int GenPort = 10911;
        public const int LoginPort = 10925;
        public const int YtPort = 10913;
        public const int DcPort = 10914;
        public const int TgPort = 10915;
        public const int CodePort = 10916;
        public const int ProbePort = 10917;
        public const int ChromePort = 10918;
        public const int RobloxPort = 10919;
        public const int AllPort = 10921;
        public const int ChatGptPort = 10922;
        public const int CustomVpnPort = 10923;
        public const int CustomProxyPort = 10924;
        const int ApiPort = 10910;
        const int PingBase = 21000;

        public static string Dir { get { return Path.Combine(Settings.Dir, "core"); } }
        public static string Exe { get { return Path.Combine(Dir, "vpnproxy-core.exe"); } }
        static string ConfigPath { get { return Path.Combine(Dir, "chain.json"); } }
        static string LogPath { get { return Path.Combine(Dir, "core.log"); } }
        public static string AccessLogPath { get { return Path.Combine(Dir, "access.log"); } }
        public static bool Installed { get { return File.Exists(Exe); } }
        public static bool Running { get { return Procs.Any("vpnproxy-core"); } }

        static Dictionary<string, object> KeepAlive(string dialerProxy)
        {
            var sockopt = Json.Obj("tcpKeepAliveIdle", 15, "tcpKeepAliveInterval", 15, "tcpNoDelay", true);
            if (dialerProxy != null) sockopt["dialerProxy"] = dialerProxy;
            return sockopt;
        }

        public static string ChoosePhysicalExit(bool happTun, string[] candidates)
        {
            return happTun && candidates.Length == 1 ? candidates[0] : "";
        }

        static string PhysicalExitForHappTun()
        {
            try
            {
                var active = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).ToArray();
                bool happTun = active.Any(n => n.Name.IndexOf("happ", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (n.Name.IndexOf("tun", StringComparison.OrdinalIgnoreCase) >= 0 || n.Description.IndexOf("tun", StringComparison.OrdinalIgnoreCase) >= 0));
                var physical = active.Where(n => (n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || n.NetworkInterfaceType == NetworkInterfaceType.Ethernet) &&
                    n.Name.IndexOf("happ", StringComparison.OrdinalIgnoreCase) < 0 &&
                    n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                    .Select(n => n.Name).Distinct().ToArray();
                return ChoosePhysicalExit(happTun, physical);
            }
            catch { return ""; }
        }

        static Dictionary<string, object> Outbound(VpnServer server, string tag)
        {
            return server.Group != null ? VpnGroup.Entrance(tag) : TransportOutbound(server.Outbound, tag);
        }

        internal static Dictionary<string,object> TransportOutbound(Dictionary<string,object> source, string tag)
        {
            var o = new Dictionary<string, object>(source);
            o["tag"] = tag;
            var stream = o.ContainsKey("streamSettings") && o["streamSettings"] is Dictionary<string, object>
                ? new Dictionary<string, object>((Dictionary<string, object>)o["streamSettings"])
                : new Dictionary<string, object>();
            var sockopt = stream.ContainsKey("sockopt") && stream["sockopt"] is Dictionary<string, object>
                ? new Dictionary<string, object>((Dictionary<string, object>)stream["sockopt"])
                : new Dictionary<string, object>();
            foreach (var pair in KeepAlive(null)) sockopt[pair.Key] = pair.Value;
            // Happ's TUN exempts its own xray.exe, but captures this independent core.
            // Preserve explicit profile binding. Only auto-bind when the physical exit is unambiguous.
            if (!sockopt.ContainsKey("interface"))
            {
                string physical = PhysicalExitForHappTun();
                if (physical.Length > 0) sockopt["interface"] = physical;
            }
            stream["sockopt"] = sockopt;
            o["streamSettings"] = stream;
            return o;
        }

        // Without a proxy (only the app lanes in use) the Epic port still needs an outbound to point at.
        static Dictionary<string, object> UaOutbound(Settings s, bool epicVpn)
        {
            if (!s.HasProxy) return Json.Obj("tag", "ua", "protocol", "freedom");
            var proxyServer = Json.Obj("address", s.HostIp, "port", s.Port);
            if (!string.IsNullOrEmpty(s.User)) proxyServer["users"] = new object[] { Json.Obj("user", s.User, "pass", s.Pass) };
            return Json.Obj("tag", "ua", "protocol", "socks", "settings", Json.Obj("servers", new object[] { proxyServer }),
                "streamSettings", Json.Obj("sockopt", KeepAlive(epicVpn ? "vpn" : null)));
        }

        // xray reads flags only before the positional arguments, so --server goes right after the subcommand.
        static bool Api(string cmd, string arg)
        {
            try
            {
                var psi = new ProcessStartInfo(Exe, "api " + cmd + " --server=127.0.0.1:" + ApiPort + " " + arg)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Dir
                };
                using (var p = Process.Start(psi))
                {
                    // Drain both pipes concurrently; synchronous ReadToEnd defeated the timeout.
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    var stderr = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return false; }
                    if (!Task.WaitAll(new Task[] { stdout, stderr }, 1000)) return false;
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        // Swaps one outbound in the running core, so Discord, VS Code and the rest keep their connections.
        // Returns false when the core would not take it; the caller then restarts the core the old way.
        internal static bool ActiveGroup()
        {
            try { return Json.Arr(Json.Get(Json.Parse(File.ReadAllText(ConfigPath)), "routing"), "balancers") != null; }
            catch { return true; } // A full reconfiguration is safer if the running config is unknown.
        }

        public static bool HotSwap(Settings s, VpnServer server, bool vpn)
        {
            if (!Running) return false;
            bool epicVpn = server != null && s.VpnEpic;
            object outbound;
            if (vpn)
            {
                if (server == null || server.Group != null || ActiveGroup()) return false;
                outbound = Outbound(server, "vpn");
            }
            else outbound = UaOutbound(s, epicVpn);
            string tag = vpn ? "vpn" : "ua";
            string file = Path.Combine(Dir, "swap.json");
            try
            {
                File.WriteAllText(file, Json.Write(Json.Obj("outbounds", new object[] { outbound })), new UTF8Encoding(false));
                bool ok = Api("rmo", tag) && Api("ado", "\"" + file + "\"");
                if (tag == "ua") Interlocked.Increment(ref uaCounterEpoch);
                if (ok && !HotRouting.RecordOutbound(tag, outbound)) { HotRouting.Invalidate(); NetMon.Note("Не удалось сохранить состояние смены маршрута"); }
                try
                {
                    File.AppendAllText(AccessLogPath, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + " ===== замена на лету: " +
                        (vpn ? "сервер " + server.Name : "прокси порт " + s.Port) + (ok ? "" : " — не вышло, перезапуск") + " =====" + Environment.NewLine);
                }
                catch { }
                return ok;
            }
            finally { try { File.Delete(file); } catch { } }
        }

        static void Launch(string configPath)
        {
            var psi = new ProcessStartInfo(Exe, "run -c \"" + configPath + "\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Dir
            };
            using (Process.Start(psi)) { }
        }

        // Game files, store pictures and everything HoYoverse: heavy and not tied to the Epic account,
        // so they go straight out instead of eating the per-GB proxy. API calls and checkout still use the proxy.
        static readonly object[] EpicDownloads =
        {
            "domain:epicgamescdn.com", "domain:download.epicgames.com", "full:epicgames-download1.akamaized.net",
            "regexp:^download[0-9]*\\.epicgames\\.com$", "domain:fastly-download.epicgames.com",
            "domain:cdn1.epicgames.com", "domain:cdn2.epicgames.com", "domain:cdn1.unrealengine.com", "domain:cdn2.unrealengine.com"
        };

        static readonly object[] StorePages = { "full:store.epicgames.com", "full:store-site-backend-static.ak.epicgames.com" };
        static readonly object[] ChromeStoreServices = StorePages.Concat(new object[] {
            "full:content-autofill.googleapis.com", "full:optimizationguide-pa.googleapis.com"
        }).ToArray();
        static readonly object[] Bulk = new object[] {
            "domain:akamaized.net",
            "domain:static-assets-prod.epicgames.com", "domain:static-assets-prod.unrealengine.com",
            "domain:store-content.ak.epicgames.com", "domain:store-site-backend-static.ak.epicgames.com",
            "domain:hoyoverse.com", "domain:mihoyo.com", "domain:yuanshen.com", "domain:hoyolab.com", "domain:genshinimpact.com"
        }.Concat(EpicDownloads).ToArray();

        // Residential pools like proxys.io refuse payment systems, so PayPal gets a proxy of its own.
        static readonly object[] PayDomains =
        {
            "domain:paypal.com", "domain:paypalobjects.com", "domain:paypal-cdn.com"
        };

        // AI sign-in pages used by VS Code and ChatGPT open in the browser.
        static readonly object[] AiSites =
        {
            "domain:openai.com", "domain:chatgpt.com", "domain:oaistatic.com", "domain:oaiusercontent.com"
        };

        static readonly object[] YouTube =
        {
            "domain:youtube.com", "domain:googlevideo.com", "domain:ytimg.com", "domain:ggpht.com", "domain:youtu.be",
            "domain:youtube-nocookie.com", "domain:youtubei.googleapis.com", "domain:youtube.googleapis.com", "domain:jnn-pa.googleapis.com"
        };

        // The checkout page and the card's 3-D Secure page. With "only payment" on, these are the only hosts
        // that need the Ukrainian IP; the rest of Epic just needs a non-Russian one, which the VPN gives.
        // ip-api.com is here so the IP check in the app shows what the checkout page sees.
        static readonly object[] EpicApi = { "domain:epicgames.com", "domain:epicgames.dev", "domain:epicgames.net" };

        static readonly object[] PaymentHosts =
        {
            "full:payment-website-pci.ol.epicgames.com", "domain:oschadbank.ua", "full:ip-api.com",
            "domain:braintree-api.com", "domain:braintreegateway.com"
        };

        static readonly object[] LoginVerificationSites =
        {
            "full:passport-api-sg.hoyoverse.com", "domain:geetest.com", "domain:geevisit.com",
            "domain:gsensebot.com", "domain:hcaptcha.com", "domain:smartcaptcha.cloud.yandex.ru"
        };

        // Epic → this socks port → Ukrainian proxy, dialed through the VPN server when one is chosen. Sniffing puts the
        // real site name back, so the proxy resolves it abroad and the ISP's DNS never gets a say.
        // Twitch uses these hosts for the player, chat, extensions, clips and VODs.
        // Shared CDNs must be matched by individual distribution name.
        static readonly string[] TwitchDomains = {
            "domain:twitch.tv", "domain:ttvnw.net", "domain:jtvnw.net", "domain:twitchcdn.net",
            "domain:ext-twitch.tv", "domain:twitchsvc.net", "domain:twitchcon.com",
            "full:ingest.global-contribute.live-video.net",
            "full:d1g1f25tn8m2e6.cloudfront.net", "full:d1m7jfoe9zdc1j.cloudfront.net",
            "full:d1mhjrowxxagfy.cloudfront.net", "full:d1ndex63qxojbr.cloudfront.net",
            "full:d1oca24q5dwo6d.cloudfront.net", "full:d1w2poirtb3as9.cloudfront.net",
            "full:d1xhnb4ptk05mw.cloudfront.net", "full:d1ymi26ma8va5x.cloudfront.net",
            "full:d2aba1wr3818hz.cloudfront.net", "full:d2dylwb3shzel1.cloudfront.net",
            "full:d2e2de1etea730.cloudfront.net", "full:d2nvs31859zcd8.cloudfront.net",
            "full:d2um2qdswy1tb0.cloudfront.net", "full:d2vjef5jvl6bfs.cloudfront.net",
            "full:d2xmjdvx03ij56.cloudfront.net", "full:d36nr0u3xmc4mm.cloudfront.net",
            "full:d3aqoihi2n8ty8.cloudfront.net", "full:d3c27h4odz752x.cloudfront.net",
            "full:d3stzm2eumvgb4.cloudfront.net", "full:d3vd9lfkzbru3h.cloudfront.net",
            "full:d6d4ismr40iw.cloudfront.net", "full:d6tizftlrpuof.cloudfront.net",
            "full:ddacn6pr5v0tl.cloudfront.net", "full:dgeft87wbj63p.cloudfront.net",
            "full:dqrpb9wgowsf5.cloudfront.net", "full:ds0h3roq6wcgc.cloudfront.net",
            "full:dykkng5hnh52u.cloudfront.net"
        };

        public static Dictionary<string, object> CreateConfig(Settings s, VpnServer server)
        {
            if (s.CustomRules.Any(r => r.Mode == "vpn") && server == null) throw new InvalidOperationException("Для своих приложений выбери VPN-сервер.");
            if (s.CustomRules.Any(r => r.Mode == "proxy") && !s.HasProxy) throw new InvalidOperationException("Для своих приложений добавь прокси.");
            bool allVpn = server != null && s.VpnAll;
            if (s.VpnAll && server == null) throw new InvalidOperationException("Выбери сервер для режима всего ПК.");
            bool epicVpn = server != null && s.VpnEpic, genVpn = server != null && s.VpnGenshin, ytVpn = server != null && s.VpnYouTube;
            bool dcVpn = server != null && s.VpnDiscord, tgVpn = server != null && s.VpnTelegram, codeVpn = server != null && s.VpnCode, chromeVpn = server != null && s.VpnChrome, robloxVpn = server != null && s.VpnRoblox, chatgptVpn = server != null && s.VpnChatGpt;
            var outbounds = new List<object> { UaOutbound(s, epicVpn) };
            if (s.HasPay)
            {
                var payServer = Json.Obj("address", s.PayHost, "port", s.PayPort);
                if (!string.IsNullOrEmpty(s.PayUser)) payServer["users"] = new object[] { Json.Obj("user", s.PayUser, "pass", s.PayPass) };
                outbounds.Add(Json.Obj("tag", "pay", "protocol", "socks", "settings", Json.Obj("servers", new object[] { payServer }),
                    "streamSettings", Json.Obj("sockopt", KeepAlive(epicVpn ? "vpn" : null))));
            }
            if (server != null) outbounds.Add(Outbound(server, "vpn"));
            outbounds.Add(Json.Obj("tag", "direct", "protocol", "freedom"));
            var rules = new List<object> { Json.Obj("type", "field", "inboundTag", new object[] { "api" }, "outboundTag", "api") };
            if (!s.EpicOn) rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "in" }, "outboundTag", "direct"));
            if (!allVpn && s.EpicOn)
            {
                if (s.SaveTraffic)
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen", "glogin" }, "domain", EpicDownloads, "outboundTag", "direct"));
                if (s.HasProxy && !(s.PayOnly && epicVpn))
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "in", "gen", "glogin" }, "domain", StorePages, "outboundTag", "ua"));
            }
            if (!allVpn && genVpn)
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen", "glogin" },
                    "network", "tcp", "port", "443", "domain", LoginVerificationSites, "outboundTag", "vpn"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "custom-vpn" }, "outboundTag", server != null ? "vpn" : "direct"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "custom-proxy" }, "outboundTag", "ua"));
            if (s.HasPay)
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "in" }, "domain", PayDomains, "outboundTag", "pay"));
            bool payOnly = s.PayOnly && epicVpn;
            // The checkout page goes through the static proxy when available (stable IP calms the payment check), else the rotating pool.
            string payTag = s.HasPay && s.PayStatic ? "pay" : "ua";
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "in" }, "domain", PaymentHosts, "outboundTag", payTag));
            if (s.SaveTraffic)
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "in" }, "domain", Bulk, "outboundTag", "direct"));
            // Connections with no site name (raw IP) are the game talking to its own servers: heavy and not Epic.
            if (s.SaveTraffic)
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "in" }, "ip", new object[] { "0.0.0.0/0" },
                    "outboundTag", "direct"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "in" }, "outboundTag", payOnly ? "vpn" : "ua"));
            // The game asks Epic for its in-game shop itself; from a Russian IP Epic returns no products.
            if (s.EpicOn)
            {
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen" }, "domain", PaymentHosts, "outboundTag", payTag));
                // Keep the long-lived EOS messaging connection on the selected VPN.
                if (epicVpn)
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen" }, "domain", new object[] { "full:connect.epicgames.dev" }, "outboundTag", "vpn"));
                // Through the residential proxy, not the VPN: Epic refuses sign-ins from datacenter (hosting) IPs.
                // Honor the same explicit proxy selection as checkout. Merely having saved
                // Pay credentials must not force game sign-in through a disabled static proxy.
                if (s.EpicApiVpn && server != null)
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen" }, "domain", new object[] { "full:api.epicgames.dev" }, "outboundTag", "vpn"));
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen" }, "domain", EpicApi, "outboundTag", payTag));
                // Opt-in experiment: both SDK API names, excluding static/CDN hosts.
                if (s.HasProxy && s.HoyoApiProxy)
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen" }, "domain", new object[] { "full:hk4e-sdk-os.hoyoverse.com", "full:hk4e-sdk-os-s.hoyoverse.com" }, "outboundTag", payTag));
            }
            // Prepared login lane: same explicit Epic/HoYo exceptions, separate VPN fallback.
            // Disabling native broad capture never changes the existing gen/wrapper routes.
            foreach (var item in rules.ToArray()) {
                var rule = (Dictionary<string, object>)item;
                var tags = Json.Arr(rule, "inboundTag");
                if (tags != null && tags.Length == 1 && Convert.ToString(tags[0]) == "gen") {
                    var login = new Dictionary<string, object>(rule);
                    login["inboundTag"] = new object[] { "glogin" }; rules.Add(login);
                }
            }
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "glogin" }, "outboundTag", "direct"));
            if (!allVpn && SdkAddressCache163.PublicV4(s.HoyoSdkDirectIp))
            {
                // Override only the TCP destination. The game still verifies TLS for the original hostname.
                const string tag = "hoyoverse-sdk-direct";
                outbounds.Add(Json.Obj("tag", tag, "protocol", "freedom",
                    "settings", Json.Obj("redirect", s.HoyoSdkDirectIp + ":443")));
                rules.Insert(1, Json.Obj("type", "field", "inboundTag", new object[] { "gen", "glogin" },
                    "domain", new object[] { "full:hk4e-sdk-os.hoyoverse.com" }, "network", "tcp", "port", "443", "outboundTag", tag));
            }
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "gen" }, "outboundTag", "direct"));
            if (codeVpn)
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "yt" }, "domain", AiSites, "outboundTag", "vpn"));
            if (ytVpn)
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "yt" }, "domain", YouTube, "outboundTag", "vpn"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "yt" }, "outboundTag", "direct"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "dc" }, "outboundTag", dcVpn ? "vpn" : "direct"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "tg" }, "outboundTag", tgVpn ? "vpn" : "direct"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "code" }, "outboundTag", codeVpn ? "vpn" : "direct"));
            if (!allVpn && s.VpnChromeEpic && s.HasProxy)
            {
                if (s.SaveTraffic && !chromeVpn)
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "cf" }, "domain", EpicDownloads, "outboundTag", "direct"));
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "cf" }, "domain", ChromeStoreServices, "outboundTag", "ua"));
            }
            if (chromeVpn)
            {
                if (!allVpn && s.ChromeTwitchDirect)
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "cf" }, "domain", TwitchDomains, "outboundTag", "direct"));
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "cf" }, "outboundTag", "vpn"));
            }
            else
            {
                // Epic's country-change / account pages check the browser IP; send them through the UA residential proxy.
                if (s.VpnChromeEpic)
                    rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "cf" }, "domain", EpicApi, "outboundTag", "ua"));
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "cf" }, "outboundTag", "direct"));
            }
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "rbx" }, "outboundTag", robloxVpn ? "vpn" : "direct"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "chatgpt" }, "outboundTag", chatgptVpn ? "vpn" : "direct"));
            bool anyVpn = s.CustomRules.Any(r => r.Mode == "vpn") || allVpn || epicVpn || genVpn || ytVpn || dcVpn || tgVpn || codeVpn || chromeVpn || robloxVpn || chatgptVpn;
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "probe" }, "outboundTag", anyVpn ? "vpn" : s.CustomRules.Any(r => r.Mode == "proxy") ? "ua" : "direct"));
            rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "all" }, "outboundTag", allVpn ? "vpn" : "direct"));
            var config = Json.Obj(
                "log", Json.Obj("loglevel", "warning", "error", LogPath, "access", AccessLogPath),
                "stats", Json.Obj(),
                "policy", Json.Obj("system", Json.Obj("statsOutboundUplink", true, "statsOutboundDownlink", true)),
                "api", Json.Obj("tag", "api", "services", new object[] { "StatsService", "HandlerService", "RoutingService" }),
                "inbounds", new object[]
                {
                    Json.Obj("tag", "chatgpt", "listen", "127.0.0.1", "port", ChatGptPort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", true, "ip", "127.0.0.1"),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "all", "listen", "127.0.0.1", "port", AllPort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", true, "ip", "127.0.0.1"),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "in", "listen", "127.0.0.1", "port", Port, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", false),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "gen", "listen", "127.0.0.1", "port", GenPort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", false),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "yt", "listen", "127.0.0.1", "port", YtPort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", false),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    // UDP on: Discord voice and Telegram calls. Sniffing lets the VPN server resolve the site itself.
                    Json.Obj("tag", "probe", "listen", "127.0.0.1", "port", ProbePort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", false)),
                    Json.Obj("tag", "dc", "listen", "127.0.0.1", "port", DcPort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", true, "ip", "127.0.0.1"),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "rbx", "listen", "127.0.0.1", "port", RobloxPort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", true, "ip", "127.0.0.1"),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "cf", "listen", "127.0.0.1", "port", ChromePort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", false),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "code", "listen", "127.0.0.1", "port", CodePort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", false),
                        "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", false)),
                    Json.Obj("tag", "tg", "listen", "127.0.0.1", "port", TgPort, "protocol", "socks",
                        "settings", Json.Obj("auth", "noauth", "udp", true, "ip", "127.0.0.1")),
                    Json.Obj("tag", "api", "listen", "127.0.0.1", "port", ApiPort, "protocol", "dokodemo-door",
                        "settings", Json.Obj("address", "127.0.0.1"))
                },
                "outbounds", outbounds.ToArray(),
                "routing", Json.Obj("rules", rules.ToArray()));
            var inbounds = ((object[])config["inbounds"]).ToList();
            foreach (var entry in new[] { new { Tag = "custom-vpn", Port = CustomVpnPort }, new { Tag = "custom-proxy", Port = CustomProxyPort }, new { Tag = "glogin", Port = LoginPort } })
                inbounds.Add(Json.Obj("tag", entry.Tag, "listen", "127.0.0.1", "port", entry.Port, "protocol", "socks", "settings", Json.Obj("auth", "noauth", "udp", false), "sniffing", Json.Obj("enabled", true, "destOverride", new object[] { "http", "tls" }, "routeOnly", entry.Tag == "glogin")));
            config["inbounds"] = inbounds.ToArray();
            if (server != null && server.Group != null) server.Group.Attach(config);
            return config;
        }

        public static void Start(Settings s, VpnServer server)
        {
            Stop();
            Directory.CreateDirectory(Dir);
            var config = CreateConfig(s, server);
            File.WriteAllText(ConfigPath, Json.Write(config), new UTF8Encoding(false));
            // Logs are kept across restarts so a failure can be looked at later; past 300 MB the file moves to *.old.log.
            foreach (var path in new[] { LogPath, AccessLogPath })
            {
                try
                {
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 300L * 1024 * 1024)
                    {
                        string old = Path.ChangeExtension(path, ".old.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(path, old);
                    }
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + " ===== ядро перезапущено, сервер: " +
                        (server != null ? server.Name : "без VPN") + ", прокси порт " + s.Port + " =====" + Environment.NewLine);
                }
                catch { }
            }
            Launch(ConfigPath);
        }

        public static bool ValidGroup(Settings s, VpnServer server)
        {
            if (server == null || server.Group == null) return true;
            try
            {
                var bytes = Encoding.UTF8.GetBytes(Json.Write(CreateConfig(s, server)));
                var check = new ProcessStartInfo(Exe, "run -test -format json -c stdin:") {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, WorkingDirectory = Dir
                };
                using (var p = Process.Start(check))
                {
                    try
                    {
                        p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                        p.StandardInput.BaseStream.Close();
                        return p.WaitForExit(5000) && p.ExitCode == 0;
                    }
                    finally { try { if (!p.HasExited) p.Kill(); } catch { } }
                }
            }
            catch { return false; }
        }

        public static void Stop() { Procs.Kill("vpnproxy-core"); }

        // Bytes that actually went through the paid proxy since the core started; -1 when it cannot be read.
        static long uaCounterEpoch;
        public static string ProxyCounterGeneration {
            get { var row = TcpTable.Read().FirstOrDefault(c => c.State == 2 && c.LocalPort == ApiPort); return (row == null ? 0 : row.Pid) + "/" + Interlocked.Read(ref uaCounterEpoch); }
        }
        public static long ProxyBytes()
        {
            try
            {
                var psi = new ProcessStartInfo(Exe, "api statsquery --server=127.0.0.1:" + ApiPort + " -pattern \"outbound>>>ua\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Dir
                };
                using (var p = Process.Start(psi))
                {
                    var outputTask = p.StandardOutput.ReadToEndAsync();
                    var errorTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return -1; }
                    if (!Task.WaitAll(new Task[] { outputTask, errorTask }, 1000) || p.ExitCode != 0) return -1;
                    string output = outputTask.Result;
                    long total = 0;
                    foreach (Match m in Regex.Matches(output, "\"value\":\\s*\"?(\\d+)")) total += long.Parse(m.Groups[1].Value);
                    return total;
                }
            }
            catch { return -1; }
        }

        public static bool WaitReady(int port, int timeoutMs)
        {
            var until = DateTime.Now.AddMilliseconds(timeoutMs);
            while (DateTime.Now < until)
            {
                try
                {
                    using (var c = new TcpClient()) { c.Connect("127.0.0.1", port); return true; }
                }
                catch { Thread.Sleep(150); }
            }
            return false;
        }

        public static string LogTail(int lines)
        {
            try
            {
                using (var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                {
                    var all = sr.ReadToEnd().Replace("\r", "").Split('\n');
                    return string.Join("\n", all.Skip(Math.Max(0, all.Length - lines)).ToArray()).Trim();
                }
            }
            catch { return ""; }
        }

        public static readonly string PingExe = Path.Combine(Dir, "vpnproxy-probe.exe");
        static readonly HashSet<Process> pingWorkers = new HashSet<Process>();
        static bool closingPings;
        public static void ClosePings()
        {
            lock (pingWorkers)
            {
                closingPings = true;
                foreach (var worker in pingWorkers) try { if (!worker.HasExited) worker.Kill(); } catch { }
            }
        }

        public static void Ping(List<VpnServer> servers)
        {
            if (servers.Count == 0) return;
            try { BundledCore.Install(PingExe); }
            catch { foreach (var server in servers) server.Ping = -1; return; }
            var singles = servers.Where(s => s.Group == null).ToList();
            var batches = new List<List<VpnServer>>();
            if (singles.Count > 0) batches.Add(singles);
            batches.AddRange(servers.Where(s => s.Group != null).Select(s => new List<VpnServer> {s}));
            Parallel.For(0, batches.Count, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i => {
                var batch = batches[i];
                try { PingBatch(batch, i == 0 ? PingBase : PingBase + singles.Count + i); }
                catch { foreach (var server in batch) server.Ping = -1; }
            });
        }

        // Groups have their own observer timetable and reserve chain. Measure through
        // that group in an isolated core, exactly as when it is selected.
        static void PingBatch(List<VpnServer> servers, int firstPort)
        {
            var inbounds = new List<object>();
            var outbounds = new List<object>();
            var rules = new List<object>();
            for (int i = 0; i < servers.Count; i++)
            {
                inbounds.Add(Json.Obj("tag", "t" + i, "listen", "127.0.0.1", "port", firstPort + i, "protocol", "socks",
                    "settings", Json.Obj("auth", "noauth")));
                outbounds.Add(Outbound(servers[i], "s" + i));
                rules.Add(Json.Obj("type", "field", "inboundTag", new object[] { "t" + i }, "outboundTag", "s" + i));
            }
            var config = Json.Obj("log", Json.Obj("loglevel", "none"), "inbounds", inbounds.ToArray(), "outbounds", outbounds.ToArray(),
                "routing", Json.Obj("rules", rules.ToArray()));
            if (servers[0].Group != null) servers[0].Group.Attach(config);
            var psi = new ProcessStartInfo(PingExe, "run -format json -c stdin:") {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, WorkingDirectory = Dir
            };
            Process worker;
            lock (pingWorkers)
            {
                if (closingPings) return;
                worker = Process.Start(psi);
                pingWorkers.Add(worker);
            }
            using (var p = worker)
            {
                try
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(Json.Write(config));
                    p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
                    p.StandardInput.BaseStream.Close();
                    var deadline = Stopwatch.StartNew();
                    while (!p.HasExited && deadline.ElapsedMilliseconds < 6000 &&
                        !TcpTable.Read().Any(c => c.State == 2 && c.LocalPort == firstPort && c.Pid == p.Id)) Thread.Sleep(75);
                    if (p.HasExited || deadline.ElapsedMilliseconds >= 6000) throw new IOException("Ping listener not ready");
                    var tasks = servers.Select((sv, i) => Task.Run(() => { sv.Ping = MeasurePing(sv, firstPort + i); })).ToArray();
                    Task.WaitAll(tasks);
                }
                finally {
                    lock (pingWorkers) pingWorkers.Remove(p);
                    try { if (!p.HasExited) p.Kill(); p.WaitForExit(3000); } catch { }
                }
            }
        }

        static int MeasurePing(VpnServer server, int port)
        {
            // A newly launched group's observer may still be deciding between its
            // primary and reserve. Report the successful request's latency only.
            var elapsed = Stopwatch.StartNew();
            int ms = Net.Latency("127.0.0.1", port, 6000);
            while (ms < 0 && server.Group != null && elapsed.ElapsedMilliseconds < 20000)
            {
                lock (pingWorkers) if (closingPings) break;
                Thread.Sleep(950);
                ms = Net.Latency("127.0.0.1", port, 4000);
            }
            return ms;
        }
    }

    class ServerList : ListBox
    {
        readonly float k;

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

        public ServerList(float scale)
        {
            k = scale;
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            Font = Theme.F(9.5f);
            ItemHeight = (int)(38 * scale);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { SetWindowTheme(Handle, "DarkMode_Explorer", null); } catch { }
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= Items.Count) return;
            var sv = Items[e.Index] as VpnServer;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(Theme.Card)) g.FillRectangle(b, e.Bounds);
            if (sel)
            {
                var r = new RectangleF(e.Bounds.X + 1, e.Bounds.Y + 2, e.Bounds.Width - 3, e.Bounds.Height - 4);
                using (var path = Theme.Round(r, 8 * k))
                using (var b = new SolidBrush(Theme.Blend(Theme.Card, Theme.Accent, 0.24f)))
                    g.FillPath(b, path);
            }
            string ping = sv.Ping == -2 ? "—" : sv.Ping < 0 ? "нет" : sv.Ping + " мс";
            Color pc = sv.Ping == -2 ? Theme.Muted : sv.Ping < 0 ? Theme.Bad : sv.Ping < 400 ? Theme.Good : sv.Ping < 1000 ? Theme.Warn : Theme.Bad;
            int pw = (int)(70 * k), pad = (int)(10 * k);
            var nameRect = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, e.Bounds.Width - pw - pad * 2, e.Bounds.Height);
            var pingRect = new Rectangle(e.Bounds.Right - pw - pad, e.Bounds.Y, pw, e.Bounds.Height);
            TextRenderer.DrawText(g, sv.Name, Font, nameRect, sel ? Color.White : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, ping, Font, pingRect, pc, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }
    }

    static class TcpTable
    {
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

        [StructLayout(LayoutKind.Sequential)]
        struct Row
        {
            public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort, Pid;
        }

        public class Conn
        {
            public uint State, Local, Remote;
            public int LocalPort, RemotePort, Pid;
        }

        static int SwapPort(uint v) { return (int)(((v & 0xFF) << 8) | ((v >> 8) & 0xFF)); }

        // IPv4 connections with their owning process (TCP_TABLE_OWNER_PID_ALL).
        public static List<Conn> Read()
        {
            var list = new List<Conn>();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                int size = 0;
                GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);
                if (size <= 0) return list;
                size += 4096;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetExtendedTcpTable(buf, ref size, false, 2, 5, 0) != 0) continue;
                    int count = Marshal.ReadInt32(buf);
                    int rowSize = Marshal.SizeOf(typeof(Row));
                    IntPtr p = IntPtr.Add(buf, 4);
                    for (int i = 0; i < count; i++, p = IntPtr.Add(p, rowSize))
                    {
                        var r = (Row)Marshal.PtrToStructure(p, typeof(Row));
                        list.Add(new Conn
                        {
                            State = r.State, Local = r.LocalAddr, Remote = r.RemoteAddr,
                            LocalPort = SwapPort(r.LocalPort), RemotePort = SwapPort(r.RemotePort), Pid = (int)r.Pid
                        });
                    }
                    return list;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return list;
        }
    }

    // Internet health diary: while the app is open it probes the connection every few seconds and writes down
    // every outage together with which network tools were running, so a slowdown can be matched to its cause.
    static class NetMon
    {
        static string LogFile { get { return Path.Combine(Settings.Dir, "net-health.log"); } }
        static readonly object gate = new object();
        static string lastTools = null;
        static DateTime lastWrite = DateTime.MinValue;
        static bool wasDown;

        static readonly string[][] Watched =
        {
            new[] { "Happ", "Happ" }, new[] { "happd", "Happ-служба" }, new[] { "xray", "xray(Happ)" }, new[] { "sing-box", "sing-box(Happ)" },
            new[] { "ProxyBridge_CLI", "ProxyBridge" }, new[] { "vpnproxy-core", "ядро" }, new[] { "tailscaled", "Tailscale" },
            new[] { "gearup_booster", "GearUP" }, new[] { "tuxlerVPN", "Tuxler" }, new[] { "AdGuardVpn", "AdGuard VPN" },
            new[] { "winws", "Zapret" }, new[] { "winws2", "Zapret2" }
        };

        public static string LogPath { get { return LogFile; } }

        static int Probe(string host)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var c = new TcpClient(AddressFamily.InterNetwork))
                {
                    var ar = c.BeginConnect(host, 443, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(3000)) return -1;
                    c.EndConnect(ar);
                    return (int)sw.ElapsedMilliseconds;
                }
            }
            catch { return -1; }
        }

        static string Tools()
        {
            return string.Join(", ", Watched.Where(w => Procs.Any(w[0])).Select(w => w[1]).Distinct().ToArray());
        }

        public static void Sample()
        {
            int a = Probe("1.1.1.1");
            int b = a < 0 ? Probe("8.8.8.8") : a;
            string tools = Tools();
            bool down = a < 0 && b < 0, slow = !down && Math.Min(a < 0 ? int.MaxValue : a, b < 0 ? int.MaxValue : b) > 800;
            bool changed = lastTools != null && tools != lastTools;
            bool heartbeat = (DateTime.Now - lastWrite).TotalSeconds >= 120;
            if (down || slow || changed || heartbeat || wasDown)
            {
                string status = down ? "!! ИНТЕРНЕТ НЕ ОТВЕЧАЕТ" : slow ? "! медленно, отклик " + Math.Min((uint)a, (uint)b) + " мс" :
                    wasDown ? "интернет вернулся, отклик " + (a >= 0 ? a : b) + " мс" : "норма, отклик " + (a >= 0 ? a : b) + " мс";
                string line = status + " | запущено: " + (tools.Length > 0 ? tools : "ничего");
                if (changed) line += " | было: " + (lastTools.Length > 0 ? lastTools : "ничего");
                Write(line);
            }
            wasDown = down;
            lastTools = tools;
        }

        public static void Note(string text) { Write("• " + text); }

        static void Write(string line)
        {
            lock (gate)
            {
                try
                {
                    lastWrite = DateTime.Now;
                    Directory.CreateDirectory(Settings.Dir);
                    File.AppendAllText(LogFile, DateTime.Now.ToString("dd.MM HH:mm:ss") + "  " + line + "\r\n", new UTF8Encoding(false));
                    if (new FileInfo(LogFile).Length > 600000)
                    {
                        var lines = File.ReadAllLines(LogFile, Encoding.UTF8);
                        File.WriteAllLines(LogFile, lines.Skip(Math.Max(0, lines.Length - 3000)).ToArray(), new UTF8Encoding(false));
                    }
                }
                catch { }
            }
        }
    }

    class IpInfo
    {
        public bool Ok, Proxy, Hosting;
        public bool GatewayAccepted, AuthRejected;
        public string Error = "", Country = "", CountryCode = "", Region = "", City = "", Isp = "", Ip = "";

        // Luhansk, Donetsk, Sevastopol and Crimea: payment systems treat them as sanctioned regions.
        static readonly string[] Occupied = { "09", "14", "40", "43" };
        // Partly occupied oblasts: not flagged, just skipped when picking a new IP.
        static readonly string[] Risky = { "23", "65" };

        public bool OccupiedRegion { get { return CountryCode == "UA" && Occupied.Contains(Region); } }
        public bool SafeForPayment { get { return Ok && CountryCode == "UA" && !Hosting && !Proxy && !OccupiedRegion && !Risky.Contains(Region); } }
    }

    class ProxyError : Exception
    {
        public ProxyError(string message) : base(message) { }
    }

    static class Net
    {
        static byte[] ReadN(Stream st, int n)
        {
            var buf = new byte[n];
            int got = 0;
            while (got < n)
            {
                int r = st.Read(buf, got, n - got);
                if (r <= 0) throw new ProxyError("соединение оборвалось");
                got += r;
            }
            return buf;
        }

        // Talks SOCKS5 by hand: .NET Framework has no SOCKS support of its own.
        public static IpInfo Check(string host, int port, string user, string pass)
        {
            return CheckGatewayAndIp(host, port, user, pass, 12000);
        }

        public static IpInfo CheckPastedProxy(string host, int port, string user, string pass)
        {
            // The optional address lookup should not hold up a manual save.
            return CheckGatewayAndIp(host, port, user, pass, 3000);
        }

        static IpInfo CheckGatewayAndIp(string host, int port, string user, string pass, int lookupTimeout)
        {
            var info = new IpInfo();
            try
            {
                using (var tcp = new TcpClient(AddressFamily.InterNetwork))
                {
                    var ar = tcp.BeginConnect(host, port, null, null);
                    using (var wait = ar.AsyncWaitHandle)
                    {
                        if (!wait.WaitOne(10000)) throw new ProxyError("истекло время подключения к шлюзу");
                        tcp.EndConnect(ar);
                    }
                    tcp.ReceiveTimeout = 12000;
                    tcp.SendTimeout = 12000;
                    var st = tcp.GetStream();

                    bool auth = !string.IsNullOrEmpty(user);
                    st.Write(new byte[] { 5, 1, (byte)(auth ? 2 : 0) }, 0, 3);
                    var r = ReadN(st, 2);
                    if (r[0] != 5) throw new ProxyError("шлюз вернул некорректный ответ SOCKS5");
                    if (r[1] != (auth ? 2 : 0)) throw new ProxyError("шлюз не принял предложенный способ входа SOCKS5");
                    if (r[1] == 2)
                    {
                        var u = Encoding.UTF8.GetBytes(user ?? "");
                        var p = Encoding.UTF8.GetBytes(pass ?? "");
                        if (u.Length > 255 || p.Length == 0 || p.Length > 255)
                            throw new ProxyError("для входа SOCKS5 нужны два поля длиной от 1 до 255 байт");
                        var a = new List<byte> { 1, (byte)u.Length };
                        a.AddRange(u);
                        a.Add((byte)p.Length);
                        a.AddRange(p);
                        st.Write(a.ToArray(), 0, a.Count);
                        var reply = ReadN(st, 2);
                        if (reply[0] != 1) throw new ProxyError("шлюз вернул некорректный ответ при входе SOCKS5");
                        if (reply[1] != 0)
                        {
                            info.AuthRejected = true;
                            throw new ProxyError("шлюз отклонил логин и пароль");
                        }
                    }

                    info.GatewayAccepted = true;
                    tcp.ReceiveTimeout = tcp.SendTimeout = lookupTimeout;
                    var dom = Encoding.ASCII.GetBytes("ip-api.com");
                    var q = new List<byte> { 5, 1, 0, 3, (byte)dom.Length };
                    q.AddRange(dom);
                    q.Add(0);
                    q.Add(80);
                    st.Write(q.ToArray(), 0, q.Count);
                    r = ReadN(st, 4);
                    if (r[0] != 5 || r[2] != 0) throw new ProxyError("некорректный ответ на запрос соединения");
                    if (r[1] != 0) throw new ProxyError("шлюз отказал в соединении (код " + r[1] + ")");
                    if (r[3] != 1 && r[3] != 3 && r[3] != 4) throw new ProxyError("неизвестный тип адреса в ответе шлюза");
                    int alen = r[3] == 1 ? 4 : r[3] == 4 ? 16 : ReadN(st, 1)[0];
                    ReadN(st, alen + 2);

                    // The proxy network silently drops about half of bare HTTP/1.0 requests; a curl-like request always gets through.
                    var http = Encoding.ASCII.GetBytes(
                        "GET /json/?fields=status,country,countryCode,region,city,isp,proxy,hosting,query&lang=ru HTTP/1.1\r\n" +
                        "Host: ip-api.com\r\nUser-Agent: curl/8.9.1\r\nAccept: */*\r\n\r\n");
                    st.Write(http, 0, http.Length);
                    // The proxy keeps the connection open after the answer, so stop as soon as the JSON is complete.
                    var ms = new MemoryStream();
                    var buf = new byte[4096];
                    string body = "";
                    int n;
                    while ((n = st.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        string resp = Encoding.UTF8.GetString(ms.ToArray());
                        int i = resp.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (i < 0) continue;
                        body = resp.Substring(i + 4);
                        if (body.TrimEnd().EndsWith("}")) break;
                    }

                    info.Ok = Str(body, "status") == "success";
                    info.Country = Str(body, "country");
                    info.CountryCode = Str(body, "countryCode");
                    info.Region = Str(body, "region");
                    info.City = Str(body, "city");
                    info.Isp = Str(body, "isp");
                    info.Ip = Str(body, "query");
                    info.Proxy = Bool(body, "proxy");
                    info.Hosting = Bool(body, "hosting");
                    if (!info.Ok) info.Error = "сервис проверки IP не ответил";
                }
            }
            catch (ProxyError ex)
            {
                info.Ok = false;
                info.Error = info.GatewayAccepted ? "Проверка внешнего IP: " + ex.Message : ex.Message;
            }
            catch (Exception)
            {
                info.Ok = false;
                info.Error = info.GatewayAccepted ? "Не удалось получить ответ сервиса проверки IP" : "Не удалось установить соединение со шлюзом SOCKS5";
            }
            return info;
        }

        // Time until the first response line of a tiny request through a local socks port; -1 if nothing came back.
        public static int Latency(string socksHost, int socksPort, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (var tcp = new TcpClient(AddressFamily.InterNetwork))
                {
                    tcp.Connect(socksHost, socksPort);
                    tcp.ReceiveTimeout = timeoutMs;
                    tcp.SendTimeout = timeoutMs;
                    var st = tcp.GetStream();
                    st.Write(new byte[] { 5, 1, 0 }, 0, 3);
                    if (ReadN(st, 2)[1] != 0) return -1;
                    var dom = Encoding.ASCII.GetBytes("www.gstatic.com");
                    var q = new List<byte> { 5, 1, 0, 3, (byte)dom.Length };
                    q.AddRange(dom);
                    q.Add(0);
                    q.Add(80);
                    st.Write(q.ToArray(), 0, q.Count);
                    var r = ReadN(st, 4);
                    if (r[1] != 0) return -1;
                    int alen = r[3] == 1 ? 4 : r[3] == 4 ? 16 : ReadN(st, 1)[0];
                    ReadN(st, alen + 2);
                    var http = Encoding.ASCII.GetBytes("GET /generate_204 HTTP/1.1\r\nHost: www.gstatic.com\r\nUser-Agent: curl/8.9.1\r\nAccept: */*\r\n\r\n");
                    st.Write(http, 0, http.Length);
                    return Encoding.ASCII.GetString(ReadN(st, 5)) == "HTTP/" ? (int)sw.ElapsedMilliseconds : -1;
                }
            }
            catch { return -1; }
        }

        public static int RouteLatency(int port, out bool alternate)
        {
            int ms = Latency("127.0.0.1", port, 6000);
            alternate = ms < 0;
            if (!alternate) return ms;
            var timer = Stopwatch.StartNew();
            var check = LaneDiagnostics.Probe(new LaneCheck { Host = "www.cloudflare.com", Port = port, Enabled = true });
            return check.Ok ? (int)timer.ElapsedMilliseconds : -1;
        }

        // Residential proxies drop a connection now and then when the exit node changes, so one retry is worth it.
        public static IpInfo CheckTwice(string host, int port, string user, string pass)
        {
            var info = Check(host, port, user, pass);
            if (info.Ok) return info;
            Thread.Sleep(700);
            return Check(host, port, user, pass);
        }

        static string Str(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? Regex.Unescape(m.Groups[1].Value) : "";
        }

        static bool Bool(string json, string key)
        {
            return Regex.IsMatch(json, "\"" + key + "\"\\s*:\\s*true");
        }

        // ProxyBridge wants an IP it can reach; the system resolver sometimes fails behind a VPN, so fall back to Google DNS.
        public static string ResolveIPv4(string host)
        {
            IPAddress ip;
            if (IPAddress.TryParse(host, out ip)) return ip.ToString();
            try
            {
                foreach (var a in Dns.GetHostAddresses(host))
                    if (a.AddressFamily == AddressFamily.InterNetwork) return a.ToString();
            }
            catch { }
            try
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                using (var wc = new WebClient())
                {
                    string s = wc.DownloadString("https://dns.google/resolve?name=" + Uri.EscapeDataString(host) + "&type=A");
                    var m = Regex.Match(s, "\"data\"\\s*:\\s*\"(\\d+\\.\\d+\\.\\d+\\.\\d+)\"");
                    if (m.Success) return m.Groups[1].Value;
                }
            }
            catch { }
            return null;
        }

        static bool Split2(string s, out string a, out string b)
        {
            int i = s.IndexOf(':');
            if (i <= 0) { a = b = null; return false; }
            a = s.Substring(0, i);
            b = s.Substring(i + 1);
            return true;
        }

        // Accepts login:pass@host:port, socks5://..., host:port:login:pass and login:pass:host:port.
        public static bool TryParseProxy(string text, out string host, out int port, out string user, out string pass)
        {
            host = user = pass = null;
            port = 0;
            string t = Regex.Replace((text ?? "").Trim(), "^[a-zA-Z0-9]+://", "");
            t = t.Split(new[] { '\r', '\n', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            int p;
            int at = t.LastIndexOf('@');
            if (at > 0)
            {
                string a1, a2, b1, b2;
                if (!Split2(t.Substring(0, at), out a1, out a2) || !Split2(t.Substring(at + 1), out b1, out b2)) return false;
                if (int.TryParse(b2, out p)) { user = a1; pass = a2; host = b1; port = p; }
                else if (int.TryParse(a2, out p)) { host = a1; port = p; user = b1; pass = b2; }
                else return false;
            }
            else
            {
                var parts = t.Split(':');
                if (parts.Length == 4 && int.TryParse(parts[1], out p)) { host = parts[0]; port = p; user = parts[2]; pass = parts[3]; }
                else if (parts.Length == 4 && int.TryParse(parts[3], out p)) { user = parts[0]; pass = parts[1]; host = parts[2]; port = p; }
                else if (parts.Length == 2 && int.TryParse(parts[1], out p)) { host = parts[0]; port = p; user = ""; pass = ""; }
                else return false;
            }
            return port > 0 && port < 65536 && !string.IsNullOrEmpty(host);
        }
    }

    class Card : Panel
    {
        public Card()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Bg;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float k = g.DpiX / 96f;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, 14 * k))
            using (var b = new SolidBrush(Theme.Card))
            using (var pen = new Pen(Theme.CardBorder))
            {
                g.FillPath(b, path);
                g.DrawPath(pen, path);
            }
        }
    }

    class FlatButton : Control
    {
        bool hover, down;
        public bool Primary;

        public FlatButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Font = Theme.F(9.5f, true);
            ForeColor = Theme.Text;
            BackColor = Theme.Card;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, Math.Min(10 * g.DpiX / 96f, Height / 2f)))
            {
                if (Primary && Enabled)
                {
                    using (var lg = new LinearGradientBrush(ClientRectangle, Theme.Accent, Theme.Accent2, 15f)) g.FillPath(lg, path);
                    if (down) using (var b = new SolidBrush(Color.FromArgb(40, 0, 0, 0))) g.FillPath(b, path);
                    else if (hover) using (var b = new SolidBrush(Color.FromArgb(28, 255, 255, 255))) g.FillPath(b, path);
                }
                else
                {
                    Color fill = Enabled ? Color.FromArgb(44, 44, 58) : Color.FromArgb(32, 32, 42);
                    if (Enabled && down) fill = Theme.Blend(fill, Color.Black, 0.15f);
                    else if (Enabled && hover) fill = Theme.Blend(fill, Color.White, 0.10f);
                    using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                    using (var pen = new Pen(Color.FromArgb(60, 255, 255, 255))) g.DrawPath(pen, path);
                }
            }
            Color fore = !Enabled ? Theme.Muted : Primary ? Color.White : Theme.Text;
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fore,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    class PowerButton : Control
    {
        public bool On;
        bool busy, hover;
        float spin;
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 30 };

        public PowerButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Theme.Bg;
            anim.Tick += delegate { spin = (spin + 14) % 360; Invalidate(); };
        }

        public void SetBusy(bool b)
        {
            busy = b;
            if (b) anim.Start(); else anim.Stop();
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) anim.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            float size = Math.Min(Width, Height);
            float pad = size * 0.1f;
            var circle = new RectangleF((Width - size) / 2 + pad, (Height - size) / 2 + pad, size - 2 * pad, size - 2 * pad);

            if (On)
            {
                for (int i = 7; i >= 1; i--)
                {
                    var glow = RectangleF.Inflate(circle, i * size * 0.011f, i * size * 0.011f);
                    using (var b = new SolidBrush(Color.FromArgb(9, Theme.Accent))) g.FillEllipse(b, glow);
                }
                using (var lg = new LinearGradientBrush(circle, Theme.Accent, Theme.Accent2, 45f)) g.FillEllipse(lg, circle);
                using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), size * 0.01f)) g.DrawEllipse(pen, circle);
            }
            else
            {
                using (var b = new SolidBrush(hover ? Color.FromArgb(40, 40, 54) : Color.FromArgb(30, 30, 40))) g.FillEllipse(b, circle);
                using (var pen = new Pen(hover ? Theme.Blend(Theme.CardBorder, Theme.Accent, 0.5f) : Theme.CardBorder, size * 0.012f))
                    g.DrawEllipse(pen, circle);
            }

            float gs = circle.Width * 0.36f;
            var glyph = new RectangleF(circle.X + (circle.Width - gs) / 2, circle.Y + (circle.Height - gs) / 2 + gs * 0.06f, gs, gs);
            Color gc = On ? Color.White : hover ? Theme.Text : Theme.Muted;
            using (var pen = new Pen(gc, size * 0.034f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (busy) g.DrawArc(pen, glyph, spin, 270);
                else
                {
                    g.DrawArc(pen, glyph, -60, 300);
                    g.DrawLine(pen, glyph.X + gs / 2, glyph.Y - gs * 0.14f, glyph.X + gs / 2, glyph.Y + gs * 0.40f);
                }
            }
        }
    }

    class ToggleSwitch : Control
    {
        bool @checked;
        float pos;   // 0 = off, 1 = on; animated for an iOS-like slide
        bool hover;
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 15 };
        public event EventHandler Changed;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            BackColor = Theme.Bg;
            anim.Tick += delegate
            {
                float target = @checked ? 1f : 0f;
                pos += (target - pos) * 0.35f;
                if (Math.Abs(target - pos) < 0.01f) { pos = target; anim.Stop(); }
                Invalidate();
            };
        }

        public bool Checked
        {
            get { return @checked; }
            set { if (@checked == value) return; @checked = value; anim.Start(); }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void Dispose(bool disposing) { if (disposing) anim.Dispose(); base.Dispose(disposing); }

        protected override void OnClick(EventArgs e)
        {
            @checked = !@checked;
            anim.Start();
            base.OnClick(e);
            if (Changed != null) Changed(this, EventArgs.Empty);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            var track = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color off = Color.FromArgb(58, 58, 74);
            Color on = Theme.Good;   // iOS-green when on
            using (var path = Theme.Round(track, Height / 2f))
            using (var b = new SolidBrush(Theme.Blend(off, on, pos)))
                g.FillPath(b, path);
            float d = Height * 0.74f;
            float y = (Height - d) / 2f;
            float x = y + (Width - d - 2 * y) * pos;
            // soft shadow under the knob
            using (var sh = new SolidBrush(Color.FromArgb(55, 0, 0, 0)))
                g.FillEllipse(sh, x, y + d * 0.10f, d, d);
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, x, y, d, d);
            if (hover)
                using (var b = new SolidBrush(Color.FromArgb(18, 255, 255, 255)))
                using (var path = Theme.Round(track, Height / 2f)) g.FillPath(b, path);
        }
    }

    class WarnRow : Panel
    {
        public readonly FlatButton Btn;
        readonly Label lbl;
        readonly Color accent, bg;
        readonly float k;

        public WarnRow(string text, string button, Color accent, float scale)
        {
            this.accent = accent;
            k = scale;
            bg = Theme.Blend(Theme.Card, accent, 0.10f);
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Theme.Bg;
            lbl = new Label
            {
                Text = text, Font = Theme.F(9f), ForeColor = Theme.Text, BackColor = bg,
                AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false
            };
            Controls.Add(lbl);
            if (button != null)
            {
                Btn = new FlatButton { Text = button, BackColor = bg };
                Controls.Add(Btn);
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int bw = Btn != null ? (int)(124 * k) : 0;
            if (Btn != null) Btn.SetBounds(Width - bw - (int)(10 * k), (Height - (int)(30 * k)) / 2, bw, (int)(30 * k));
            int left = (int)(32 * k);
            lbl.SetBounds(left, (int)(3 * k), Width - left - bw - (int)(18 * k), Height - (int)(6 * k));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, 12 * k))
            using (var b = new SolidBrush(bg))
            using (var pen = new Pen(Color.FromArgb(110, accent)))
            {
                g.FillPath(b, path);
                g.DrawPath(pen, path);
            }
            float d = 8 * k;
            using (var b = new SolidBrush(accent)) g.FillEllipse(b, 14 * k, (Height - d) / 2, d, d);
        }
    }

    static class SubscriptionMenu
    {
        public static ContextMenuStrip Create(Control owner)
        {
            var menu = new ContextMenuStrip();
            owner.Disposed += (sender, e) => menu.Dispose();
            return menu;
        }
    }

    static class InputDialog
    {
        public static string Ask(IWin32Window owner, string title, string prompt, string value, float k)
        {
            Func<float, int> sc = v => (int)Math.Round(v * k);
            using (var f = new Form())
            {
                f.Text = title;
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.MaximizeBox = f.MinimizeBox = false;
                f.ShowInTaskbar = false;
                f.StartPosition = FormStartPosition.CenterParent;
                f.BackColor = Theme.Bg;
                f.ForeColor = Theme.Text;
                f.Font = Theme.F(9.5f);
                f.ClientSize = new Size(sc(460), sc(186));
                var lbl = new Label { Text = prompt, AutoSize = false, ForeColor = Theme.Muted, BackColor = Theme.Bg, UseMnemonic = false };
                lbl.SetBounds(sc(20), sc(16), sc(420), sc(44));
                var tb = new TextBox { Text = value, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.F(10f) };
                tb.SetBounds(sc(20), sc(68), sc(420), sc(28));
                var ok = new FlatButton { Text = "Сохранить", Primary = true, BackColor = Theme.Bg };
                ok.SetBounds(sc(250), sc(126), sc(190), sc(38));
                var cancel = new FlatButton { Text = "Отмена", BackColor = Theme.Bg };
                cancel.SetBounds(sc(20), sc(126), sc(140), sc(38));
                string result = null;
                ok.Click += delegate { result = tb.Text; f.Close(); };
                cancel.Click += delegate { f.Close(); };
                tb.KeyDown += (s, e) =>
                {
                    if (e.KeyCode == Keys.Enter) { result = tb.Text; e.SuppressKeyPress = true; f.Close(); }
                    else if (e.KeyCode == Keys.Escape) f.Close();
                };
                f.Controls.AddRange(new Control[] { lbl, tb, ok, cancel });
                f.HandleCreated += delegate { Theme.DarkTitle(f.Handle); };
                f.ShowDialog(owner);
                return result;
            }
        }
    }

    // The app runs only with a key bound to this PC: the owner signs the PC code with the same private key that signs updates.
    static class License
    {
        public static string KeyPath { get { return Path.Combine(Settings.Dir, "license.key"); } }
        static string OwnerKeyPath { get { return Path.Combine(Settings.Dir, "src", "update-key.private.xml"); } }
        public static bool IsOwner { get { return File.Exists(OwnerKeyPath); } }

        public static string MachineCode()
        {
            string guid = "";
            try
            {
                using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                    if (key != null) guid = key.GetValue("MachineGuid") as string ?? "";
            }
            catch { }
            using (var sha = SHA256.Create())
            {
                string h = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("VPNProxy-license:" + guid))).Replace("-", "");
                return h.Substring(0, 4) + "-" + h.Substring(4, 4) + "-" + h.Substring(8, 4);
            }
        }

        public static string NormalizeCode(string code)
        {
            string c = Regex.Replace((code ?? "").ToUpperInvariant(), "[^0-9A-F]", "");
            return c.Length != 12 ? null : c.Substring(0, 4) + "-" + c.Substring(4, 4) + "-" + c.Substring(8, 4);
        }

        static byte[] Payload(string code) { return Encoding.UTF8.GetBytes("VPNProxy-license:" + code); }

        public static bool Check(string key)
        {
            try
            {
                byte[] sig = Convert.FromBase64String(Regex.Replace(key ?? "", @"\s", ""));
                using (var rsa = new RSACryptoServiceProvider())
                {
                    rsa.FromXmlString(Updater.PublicKey);
                    return rsa.VerifyData(Payload(MachineCode()), sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch { return false; }
        }

        public static bool Valid()
        {
            try { return File.Exists(KeyPath) && Check(File.ReadAllText(KeyPath)); } catch { return false; }
        }

        public static void Save(string key) { File.WriteAllText(KeyPath, Regex.Replace(key, @"\s", "")); }

        // Owner side only: needs the private key that lives next to the source.
        public static string Issue(string code)
        {
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.FromXmlString(File.ReadAllText(OwnerKeyPath));
                return Convert.ToBase64String(rsa.SignData(Payload(code), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            }
        }

        public static bool Activate()
        {
            if (Valid()) return true;
            // The owner's own PC activates itself.
            if (IsOwner)
            {
                try { Save(Issue(MachineCode())); if (Valid()) return true; } catch { }
            }
            using (var f = new ActivationForm()) return f.ShowDialog() == DialogResult.OK;
        }
    }

    class ActivationForm : Form
    {
        public ActivationForm()
        {
            float k;
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            Func<float, int> sc = v => (int)Math.Round(v * k);
            string code = License.MachineCode();
            Text = "VPN Proxy — активация";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F(9.5f);
            ClientSize = new Size(sc(460), sc(330));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var info = new Label
            {
                Text = "Программа работает только по ключу.\nОтправь этот код владельцу программы — он пришлёт ключ.",
                AutoSize = false, ForeColor = Theme.Muted, BackColor = Theme.Bg, UseMnemonic = false
            };
            info.SetBounds(sc(20), sc(16), sc(420), sc(44));
            var codeBox = new TextBox
            {
                Text = code, ReadOnly = true, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.F(16f, true), TextAlign = HorizontalAlignment.Center
            };
            codeBox.SetBounds(sc(20), sc(66), sc(260), sc(36));
            var copy = new FlatButton { Text = "Скопировать", BackColor = Theme.Bg };
            copy.SetBounds(sc(290), sc(66), sc(150), sc(36));
            copy.Click += delegate { try { Clipboard.SetText(code); copy.Text = "Скопировано"; } catch { } };

            var keyLbl = new Label { Text = "Ключ от владельца:", AutoSize = false, ForeColor = Theme.Muted, BackColor = Theme.Bg };
            keyLbl.SetBounds(sc(20), sc(120), sc(420), sc(20));
            var keyBox = new TextBox
            {
                Multiline = true, BackColor = Theme.Card, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle,
                Font = Theme.F(8.5f), ScrollBars = ScrollBars.Vertical
            };
            keyBox.SetBounds(sc(20), sc(142), sc(420), sc(100));
            var status = new Label { AutoSize = false, ForeColor = Theme.Bad, BackColor = Theme.Bg, UseMnemonic = false };
            status.SetBounds(sc(20), sc(246), sc(420), sc(20));

            var ok = new FlatButton { Text = "Активировать", Primary = true, BackColor = Theme.Bg };
            ok.SetBounds(sc(250), sc(274), sc(190), sc(38));
            var cancel = new FlatButton { Text = "Выход", BackColor = Theme.Bg };
            cancel.SetBounds(sc(20), sc(274), sc(140), sc(38));
            ok.Click += delegate
            {
                if (!License.Check(keyBox.Text))
                {
                    status.Text = "Ключ не подходит к этому компьютеру.";
                    return;
                }
                License.Save(keyBox.Text);
                DialogResult = DialogResult.OK;
                Close();
            };
            cancel.Click += delegate { Close(); };
            Controls.AddRange(new Control[] { info, codeBox, copy, keyLbl, keyBox, status, ok, cancel });
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitle(Handle);
        }
    }

    // Updates come from GitHub releases. Each release carries VPNProxy.exe plus VPNProxy.exe.sig,
    // an RSA signature made with the owner's private key, so a swapped file on GitHub is never installed.
    static class BundledCore
    {
        public const string Hash = "d5b558191cccb1e92a5772b68b8cab67717b26f634b0f15153215f65ae982a7e";
        public static bool IsCurrent(string path)
        {
            if (!File.Exists(path)) return false;
            using (var sha = SHA256.Create())
            using (var file = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "").Equals(Hash, StringComparison.OrdinalIgnoreCase);
        }
        public static void Install(string target)
        {
            if (IsCurrent(target)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            string temp = target + ".new";
            try
            {
                using (var resource = typeof(BundledCore).Assembly.GetManifestResourceStream("VPNProxy.Xray"))
                {
                    if (resource == null) throw new Exception("В сборке отсутствует VPN-ядро.");
                    using (var file = File.Create(temp)) resource.CopyTo(file);
                }
                if (!IsCurrent(temp)) throw new Exception("Контрольная сумма VPN-ядра не совпала.");
                if (File.Exists(target)) File.Replace(temp, target, target + ".before-1.40-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
                else File.Move(temp, target);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    static class Updater
    {
        public const string Version = "1.64.9";
        public const string Repo = "WarmYaeShop/vpn-proxy";
        public const string PublicKey = "<RSAKeyValue><Modulus>1bxbzOmFzGftRnBv6ZFH6Hv9E7jN/CYK7SL+pLezewpaAzxl96aWqENhQ1VOFku32fozehNvmK/8EN8LZ0ehwKkHrWtehtj0sVDdWG751QQFyFMvgrZjWghGlc96PKIgM1OMUABxrSwsdbHR/IbD+0P81la0LZf07lf2rK+z14iS9skQTIspf+7GYS0GEY8hlIfIig8WDkBoSxG4gHdPQI23BH9AY5Yvqi+NZ6NXkdNjPRUMDZfLlrGTrlKKE3Vhq0xp6mtZZA/f9BvL7wpXF+EEtf+LH7653LZoghgNSwfhaLWg/qflkxKCtHsnonORDCz/0IgcGrwGeTuLYgOiwHm+1cPAo1rV9L22iK94avnkJxJRpO90JfnY4430StjMOpWVqTsYs5X4VuOJCMBOv6Tq9A6IEHSTj/zt1nGUVqN25HD0ivCbWnJ8HpZOLQd9klVt5vzUPrgKqmAStM3Xi1Vzc+TmPhkQ+UyziPfZB3liLdYFZya9tPKxsK5Wjw+d</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        public class Release
        {
            public Version Ver;
            public string Tag, Notes, ExeUrl, SigUrl;
        }

        public static string ExePath { get { return Application.ExecutablePath; } }
        static string OldPath { get { return Path.Combine(Path.GetDirectoryName(ExePath), "VPNProxy.old.exe"); } }
        static string NewPath { get { return Path.Combine(Path.GetDirectoryName(ExePath), "VPNProxy.new.exe"); } }

        static WebClient Client()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
            var wc = new WebClient { Encoding = Encoding.UTF8 };
            wc.Headers[HttpRequestHeader.UserAgent] = "VPNProxy/" + Version;
            return wc;
        }

        static Version Parse(string tag)
        {
            var m = Regex.Match(tag ?? "", @"\d+(\.\d+){0,3}");
            Version v;
            if (!m.Success || !System.Version.TryParse(m.Value.Contains(".") ? m.Value : m.Value + ".0", out v)) return null;
            return v;
        }

        public static bool IsNewer(Release r) { return r != null && r.Ver > Parse(Version); }

        // Returns null when the repository has no release yet.
        public static Release Latest()
        {
            string json;
            try
            {
                using (var wc = Client())
                {
                    wc.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
                    json = wc.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest");
                }
            }
            catch (WebException e)
            {
                var resp = e.Response as HttpWebResponse;
                if (resp != null && resp.StatusCode == HttpStatusCode.NotFound) return null;
                throw;
            }
            var o = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (o == null) return null;
            var r = new Release { Tag = o.ContainsKey("tag_name") ? o["tag_name"] as string : "", Notes = o.ContainsKey("body") ? (o["body"] as string ?? "") : "" };
            r.Ver = Parse(r.Tag);
            var assets = o.ContainsKey("assets") ? o["assets"] as object[] : null;
            if (assets != null)
                foreach (var a in assets.OfType<Dictionary<string, object>>())
                {
                    string name = a["name"] as string, url = a["browser_download_url"] as string;
                    if (string.Equals(name, "VPNProxy.exe", StringComparison.OrdinalIgnoreCase)) r.ExeUrl = url;
                    else if (string.Equals(name, "VPNProxy.exe.sig", StringComparison.OrdinalIgnoreCase)) r.SigUrl = url;
                }
            return r.Ver == null || r.ExeUrl == null || r.SigUrl == null ? null : r;
        }

        public static bool Verify(byte[] exe, byte[] sig)
        {
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.FromXmlString(PublicKey);
                return rsa.VerifyData(exe, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            }
        }

        // Downloads, checks the signature and swaps the exe. A running exe can be renamed on Windows, just not overwritten.
        public static void Install(Release r)
        {
            UpgradeSafety162.RequireClosedGameForMigration("");
            byte[] exe, sig;
            using (var wc = Client())
            {
                exe = wc.DownloadData(r.ExeUrl);
                string sigText = wc.DownloadString(r.SigUrl).Trim();
                sig = Convert.FromBase64String(sigText);
            }
            if (!Verify(exe, sig)) throw new Exception("подпись файла не совпала — обновление не установлено");
            UpgradeSafety162.RequireClosedGameForMigration("");
            File.WriteAllBytes(NewPath, exe);
            if (File.Exists(OldPath)) File.Delete(OldPath);
            File.Move(ExePath, OldPath);
            try { File.Move(NewPath, ExePath); }
            catch { File.Move(OldPath, ExePath); throw; }
        }

        public static void Relaunch()
        {
            Process.Start(new ProcessStartInfo(ExePath, "--after-update") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(ExePath) });
        }

        public static void CleanUp()
        {
            // Retain the previous executable until the next verified update, for recovery.
            try { if (File.Exists(NewPath)) File.Delete(NewPath); } catch { }
        }
    }

    // One line per day: date, how many checkouts, how many bytes went through the paid proxy. Kept 60 days.
    static class History
    {
        static string Path_ { get { return System.IO.Path.Combine(Settings.Dir, "history.tsv"); } }

        public static void Set(string day, int pays, long bytes)
        {
            var map = Load();
            map[day] = pays + "\t" + bytes;
            var keys = map.Keys.OrderByDescending(x => x).Take(60).ToList();
            var sb = new StringBuilder();
            foreach (var d in keys) sb.Append(d + "\t" + map[d] + "\n");
            try { File.WriteAllText(Path_, sb.ToString(), new UTF8Encoding(false)); } catch { }
        }

        static Dictionary<string, string> Load()
        {
            var map = new Dictionary<string, string>();
            try
            {
                if (File.Exists(Path_))
                    foreach (var line in File.ReadAllLines(Path_))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length >= 3) map[parts[0]] = parts[1] + "\t" + parts[2];
                    }
            }
            catch { }
            return map;
        }

        // Builds a human-readable report and returns its file path.
        public static string Render()
        {
            var ru = new CultureInfo("ru-RU");
            var map = Load();
            var sb = new StringBuilder();
            sb.Append("История трафика прокси (старые оценки отражают подключения к странице)\r\n");
            sb.Append("(VPN по подписке сюда не входит)\r\n\r\n");
            long totalBytes = 0; int totalPays = 0;
            foreach (var d in map.Keys.OrderByDescending(x => x))
            {
                var parts = map[d].Split('\t');
                int pays; long bytes;
                int.TryParse(parts[0], out pays); long.TryParse(parts[1], out bytes);
                totalPays += pays; totalBytes += bytes;
                string date = d.Length == 8 ? d.Substring(6, 2) + "." + d.Substring(4, 2) + "." + d.Substring(0, 4) : d;
                sb.Append(date + "   старая оценка обращений: " + pays + "   прокси: " + Mb(bytes, ru) + "\r\n");
            }
            if (map.Count == 0) sb.Append("Пока пусто.\r\n");
            else sb.Append("\r\nВсего старых оценок обращений " + totalPays + ", прокси " + Mb(totalBytes, ru) + "\r\n");
            string path = System.IO.Path.Combine(Settings.Dir, "история.txt");
            try { File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true)); } catch { }
            return path;
        }

        static string Mb(long b, CultureInfo ru)
        {
            return b < 1048576 ? (b / 1024.0).ToString("0", ru) + " КБ" : (b / 1048576.0).ToString("0.#", ru) + " МБ";
        }
    }

    class Warning
    {
        public string Key, Text, Button;
        public Color Color;
        public Action Fix;
    }

    partial class MainForm : Form
    {
        readonly Settings s = Settings.Load();
        readonly float k;
        readonly PowerButton power = new PowerButton();
        readonly PowerButton powerVpn = new PowerButton();
        readonly Label title, subtitle, stateLabel, stateHint, ipMain, ipSub, proxyMain, proxySub, footer, powerCap, powerVpnCap;
        readonly LinkLabel logLink, netLink, payLink, updLink, keyLink, histLink;
        Updater.Release pendingUpdate;
        bool updBusy;
        readonly System.Windows.Forms.Timer netTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        bool netBusy;
        readonly Card ipCard = new Card(), proxyCard = new Card();
        readonly FlatButton btnNewIp, btnCheck, btnPaste, btnGenReset, btnGameRestart, btnNewPurchase, btnFullOff, btnClearCache, btnNetReset;
        readonly Label trafficReadout = new Label { ForeColor = Theme.Muted, BackColor = Theme.Bg, Font = Theme.F(9f), Text = "Расход прокси: проверяется…" };
        readonly FlatButton resetTraffic = new FlatButton { Text = "Сброс", Font = Theme.F(9f) };
        readonly WarningViewport warnHost = new WarningViewport { BackColor = Theme.Bg };
        readonly ToggleSwitch gearSwitch = new ToggleSwitch();
        readonly Label gearLabel;
        readonly ToggleSwitch trafficSwitch = new ToggleSwitch();
        readonly ToggleSwitch epicApiVpnSwitch = new ToggleSwitch();
        Label epicApiVpnLabel;
        readonly ToggleSwitch hoyoApiProxySwitch = new ToggleSwitch();
        readonly Label hoyoApiProxyLabel;
        readonly ToggleSwitch payOnlySwitch = new ToggleSwitch();
        readonly ToggleSwitch autoIpSwitch = new ToggleSwitch();
        readonly Label autoIpLabel;
        readonly ToggleSwitch payStaticSwitch = new ToggleSwitch();
        readonly Label payStaticLabel;
        readonly Label payOnlyLabel;
        readonly Label trafficLabel;
        readonly Card vpnCard = new Card();
        readonly ToggleSwitch epicVpnSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch genVpnSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch ytVpnSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch dcVpnSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch tgVpnSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch codeVpnSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch chromeVpnSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch chromeTwitchSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly Label chromeTwitchLabel;
        readonly ToggleSwitch chromeEpicSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch robloxSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly ToggleSwitch chatgptSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly Label chatgptLabel = new Label { BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F(9.5f), TextAlign = ContentAlignment.MiddleLeft };
        readonly ToggleSwitch autoServerSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly Label vpnCap, subTitleLbl, subInfoLbl, vpnStatus, epicVpnLabel, genVpnLabel, ytVpnLabel, dcVpnLabel, tgVpnLabel, codeVpnLabel, chromeVpnLabel, chromeEpicLabel, robloxLabel, autoServerLabel;
        readonly FlatButton btnSubUpdate, btnSubPing, btnSubEdit, btnSubDelete;
        readonly ServerList serverList;
        List<VpnServer> servers = new List<VpnServer>();
        bool suppressSelect, subBusy;
        readonly System.Windows.Forms.Timer poll = new System.Windows.Forms.Timer { Interval = 2500 };
        readonly System.Windows.Forms.Timer ipTimer = new System.Windows.Forms.Timer { Interval = 180000 };
        readonly System.Windows.Forms.Timer statsTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        readonly System.Windows.Forms.Timer healthTimer = new System.Windows.Forms.Timer { Interval = 30000 };
        bool ipBusy;
        bool busy;
        string warnKey;
        string currentIp = "";
        int currentIpPort;
        bool proxyOut;

        [DllImport("wininet.dll")]
        static extern bool InternetSetOption(IntPtr h, int option, IntPtr buffer, int len);

        int Sc(float v) { return (int)Math.Round(v * k); }

        Label MkLabel(string text, Font font, Color fore, Color back)
        {
            return new Label { Text = text, Font = font, ForeColor = fore, BackColor = back, AutoSize = false, UseMnemonic = false };
        }

        readonly ToggleSwitch allSwitch = new ToggleSwitch { BackColor = Theme.Card };
        readonly Label allLabel = new Label { Text = "Весь ПК · интернет приложений", ForeColor = Theme.Text, BackColor = Theme.Card, Font = Theme.F(10f, true), TextAlign = ContentAlignment.MiddleLeft };
        readonly Label allHint = new Label { Text = "TCP/UDP · кроме локальной сети и VPN-процессов", ForeColor = Theme.Muted, BackColor = Theme.Card, Font = Theme.F(8f) };
        readonly FlatButton connectionTab = new FlatButton { Text = "Подключение", Primary = true, BackColor = Theme.Bg };
        readonly FlatButton toolsTab = new FlatButton { Text = "Настройки и помощь", BackColor = Theme.Bg };
        readonly FlatButton btnLanes = new FlatButton { Text = "Проверить приложения", Font = Theme.F(9f) };
        readonly FlatButton btnRepair = new FlatButton { Text = "Починить соединение", Font = Theme.F(9f, true), Primary = true };
        readonly FlatButton btnRollback = new FlatButton { Text = "Откатить последний патч", Font = Theme.F(9f) };
        readonly FlatButton btnCustomApps = new FlatButton { Text = "Свои приложения", Font = Theme.F(9f) };
        readonly FlatButton btnGenshinCheck = new FlatButton { Text = "Проверить вход и оплату Genshin", Font = Theme.F(9f) };
        readonly FlatButton btnReport = new FlatButton { Text = "Сохранить отчёт об ошибке", Font = Theme.F(9f) };
        readonly Label[] laneSummaries = Enumerable.Range(0,10).Select(i => new Label { ForeColor = Theme.Muted, BackColor = Theme.Card, Font = Theme.F(9f), AutoEllipsis = true }).ToArray();
        LaneCheck[] preflightResults;
        int preflightRevision = -1;
        readonly ToolTip laneTips = new ToolTip { AutoPopDelay = 15000 };
        readonly Label[] laneDots = Enumerable.Range(0,10).Select(i => new Label { Text = "●", ForeColor = Theme.Muted, BackColor = Theme.Card, Font = Theme.F(9f), TextAlign = ContentAlignment.MiddleCenter }).ToArray();
        LaneCheck[] laneResults;
        int laneResultsRevision = -1;
        bool laneCheckBusy;
        DateTime lastLaneCheck = DateTime.MinValue;
        bool toolsView;
        int lastWarningHeight;

        public MainForm()
        {
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            Text = "VPN Proxy";
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F(9.5f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            DoubleBuffered = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            title = MkLabel("VPN Proxy", Theme.F(17f, true), Theme.Text, Theme.Bg);
            subtitle = MkLabel("Раздельное подключение приложений", Theme.F(9.5f), Theme.Muted, Theme.Bg);
            stateLabel = MkLabel("", Theme.F(12f, true), Theme.Text, Theme.Bg);
            stateLabel.TextAlign = ContentAlignment.MiddleCenter;
            stateHint = MkLabel("", Theme.F(9f), Theme.Muted, Theme.Bg);
            stateHint.TextAlign = ContentAlignment.MiddleCenter;
            power.Click += delegate { Toggle(); };
            powerVpn.Click += delegate { ToggleVpnButton(); };
            powerCap = MkLabel("ПРОКСИ", Theme.F(8.5f, true), Theme.Muted, Theme.Bg);
            powerCap.TextAlign = ContentAlignment.MiddleCenter;
            powerVpnCap = MkLabel("VPN", Theme.F(8.5f, true), Theme.Muted, Theme.Bg);
            powerVpnCap.TextAlign = ContentAlignment.MiddleCenter;

            var ipCap = MkLabel("IP ДЛЯ ЭПИКА", Theme.F(8f, true), Theme.Muted, Theme.Card);
            ipMain = MkLabel("…", Theme.F(12.5f, true), Theme.Text, Theme.Card);
            ipSub = MkLabel("", Theme.F(9f), Theme.Muted, Theme.Card);
            btnNewIp = new FlatButton { Text = "Другой IP", Primary = true };
            btnCheck = new FlatButton { Text = "Проверить" };
            btnNewIp.Click += delegate { NewIp(); };
            btnCheck.Click += delegate { CheckIp(false); };
            ipCard.Controls.AddRange(new Control[] { ipCap, ipMain, ipSub, btnNewIp, btnCheck });
            ipCap.SetBounds(Sc(18), Sc(14), Sc(340), Sc(16));
            ipMain.SetBounds(Sc(18), Sc(32), Sc(346), Sc(28));
            ipSub.SetBounds(Sc(18), Sc(60), Sc(346), Sc(20));
            btnNewIp.SetBounds(Sc(18), Sc(88), Sc(168), Sc(34));
            btnCheck.SetBounds(Sc(194), Sc(88), Sc(168), Sc(34));

            var pCap = MkLabel("ПРОКСИ", Theme.F(8f, true), Theme.Muted, Theme.Card);
            proxyMain = MkLabel("", Theme.F(10.5f, true), Theme.Text, Theme.Card);
            proxySub = MkLabel("", Theme.F(9f), Theme.Muted, Theme.Card);
            btnPaste = new FlatButton { Text = "Вставить новый прокси" };
            btnPaste.Click += delegate { PasteProxy(); };
            payLink = new LinkLabel
            {
                Font = Theme.F(9f), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2, BackColor = Theme.Card,
                AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, LinkBehavior = LinkBehavior.HoverUnderline
            };
            payLink.LinkClicked += delegate { EditPayProxy(); };
            proxyCard.Controls.AddRange(new Control[] { pCap, proxyMain, proxySub, btnPaste, payLink });
            payLink.SetBounds(Sc(18), Sc(124), Sc(346), Sc(22));
            pCap.SetBounds(Sc(18), Sc(14), Sc(340), Sc(16));
            proxyMain.SetBounds(Sc(18), Sc(32), Sc(346), Sc(24));
            proxySub.SetBounds(Sc(18), Sc(56), Sc(346), Sc(20));
            btnPaste.SetBounds(Sc(18), Sc(84), Sc(344), Sc(34));

            gearLabel = MkLabel("Ставить GearUP на паузу, пока прокси включён", Theme.F(9f), Theme.Text, Theme.Bg);
            gearLabel.TextAlign = ContentAlignment.MiddleLeft;
            gearSwitch.Checked = s.PauseGearUp;
            gearSwitch.Changed += delegate { s.PauseGearUp = gearSwitch.Checked; s.Save(); };
            trafficLabel = MkLabel("Геншин и загрузки — мимо прокси (экономия)", Theme.F(9f), Theme.Text, Theme.Bg);
            trafficLabel.TextAlign = ContentAlignment.MiddleLeft;
            trafficSwitch.Checked = s.SaveTraffic;
            trafficSwitch.Changed += delegate { TrafficSwitched(); };
            payOnlyLabel = MkLabel("Экономный режим · только оплата через прокси", Theme.F(9f), Theme.Text, Theme.Bg);
            payOnlyLabel.TextAlign = ContentAlignment.MiddleLeft;
            payOnlySwitch.Checked = s.PayOnly;
            payOnlySwitch.Changed += delegate { PayOnlySwitched(); };
            epicApiVpnLabel = MkLabel("Проверка покупок Epic через VPN · тест", Theme.F(9f), Theme.Text, Theme.Bg);
            epicApiVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            epicApiVpnSwitch.Checked = s.EpicApiVpn;
            epicApiVpnSwitch.Changed += delegate { EpicApiVpnSwitched(); };
            laneTips.SetToolTip(epicApiVpnLabel, "api.epicgames.dev в линии Genshin и лаунчера через выбранный VPN. При включённом прокси Epic. Режим всего ПК использует свои маршруты. Изменяет страну проверки покупок. Открытые соединения сохраняют прежний маршрут до переподключения.");
            InitializeLogin161();
            hoyoApiProxyLabel = MkLabel("API HoYoverse через прокси · тест", Theme.F(9f), Theme.Text, Theme.Bg);
            hoyoApiProxyLabel.TextAlign = ContentAlignment.MiddleLeft;
            hoyoApiProxySwitch.Checked = s.HoyoApiProxy;
            hoyoApiProxySwitch.Changed += delegate { HoyoApiProxySwitched(); };
            string hoyoApiTip = "Два адреса HoYo SDK в Genshin — через прокси оплаты. Правило действует отдельно от переключателя входа. Работает при включённом прокси Epic; режим всего ПК использует свои маршруты. Только служебные HTTPS-запросы этих адресов добавляют расход прокси, не вся игра. Выдача товара не гарантируется. Открытые TCP-соединения сохраняют прежний маршрут до переподключения. Выключение возвращает обычный маршрут без перезапуска ядра.";
            if (s.HoyoSdkDirectIp.Length > 0)
                hoyoApiTip = "Для hk4e-sdk-os.hoyoverse.com:443 задан прямой адрес " + s.HoyoSdkDirectIp +
                    ". Этот переключатель управляет вторым адресом SDK (hk4e-sdk-os-s.hoyoverse.com). Режим всего ПК использует выбранный VPN.";
            laneTips.SetToolTip(hoyoApiProxyLabel, hoyoApiTip);
            laneTips.SetToolTip(hoyoApiProxySwitch, hoyoApiTip);
            autoIpLabel = MkLabel("Сам менять IP, если он плохой", Theme.F(9f), Theme.Text, Theme.Bg);
            autoIpLabel.TextAlign = ContentAlignment.MiddleLeft;
            autoIpSwitch.Checked = s.AutoIp;
            autoIpSwitch.Changed += delegate
            {
                s.AutoIp = autoIpSwitch.Checked;
                s.Save();
                NetMon.Note("сам менять IP: " + (s.AutoIp ? "да" : "нет"));
            };
            payStaticLabel = MkLabel("Оплата Эпика через статический прокси (стабильный IP)", Theme.F(9f), Theme.Text, Theme.Bg);
            payStaticLabel.TextAlign = ContentAlignment.MiddleLeft;
            payStaticSwitch.Checked = s.PayStatic;
            payStaticSwitch.Changed += async delegate
            {
                s.PayStatic = payStaticSwitch.Checked;
                s.Save();
                NetMon.Note("оплата через статический прокси: " + (s.PayStatic ? "да" : "нет"));
                if (Bridge.Running && Core.Installed) await ApplyProxyChange();
            };

            btnGenReset = new FlatButton { Text = "Сбросить ID устройства Геншина (много попыток входа)", Font = Theme.F(9f) };
            btnGenReset.Click += delegate { ResetGenshinDevice(); };
            btnFullOff = new FlatButton { Text = "Выключить программу полностью", Font = Theme.F(9f) };
            btnFullOff.Click += delegate { FullOff(); };
            btnClearCache = new FlatButton { Text = "Очистить кэш Эпика и браузера", Font = Theme.F(9f) };
            btnClearCache.Click += delegate { ClearCache(); };
            btnNetReset = new FlatButton { Text = "Сбросить сеть Windows (перезагрузит ПК)", Font = Theme.F(9f) };
            btnNetReset.Click += delegate { NetReset(); };
            btnGameRestart = new FlatButton { Text = "Перезапустить Эпик и Геншин (не грузятся товары)", Font = Theme.F(9f, true), Primary = true };
            btnGameRestart.Click += delegate { RestartEpicAndGenshin(); };
            btnNewPurchase = new FlatButton { Text = "Новая покупка (новый IP и перезапуск VPN)", Font = Theme.F(9f, true) };
            btnNewPurchase.Click += delegate { NewPurchase(); };

            vpnCap = MkLabel("VPN", Theme.F(8f, true), Theme.Muted, Theme.Card);
            epicVpnLabel = MkLabel("VPN на Эпик (оплата)", Theme.F(9.5f), Theme.Text, Theme.Card);
            epicVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            genVpnLabel = MkLabel("Геншин · вход и капча", Theme.F(9.5f), Theme.Text, Theme.Card);
            genVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            ytVpnLabel = MkLabel("VPN на YouTube (в браузере)", Theme.F(9.5f), Theme.Text, Theme.Card);
            ytVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            dcVpnLabel = MkLabel("VPN на Discord", Theme.F(9.5f), Theme.Text, Theme.Card);
            dcVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            tgVpnLabel = MkLabel("VPN на Telegram", Theme.F(9.5f), Theme.Text, Theme.Card);
            tgVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            codeVpnLabel = MkLabel("VPN на VS Code", Theme.F(9.5f), Theme.Text, Theme.Card);
            codeVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            chromeVpnLabel = MkLabel("VPN на весь Chrome", Theme.F(9.5f), Theme.Text, Theme.Card);
            chromeVpnLabel.TextAlign = ContentAlignment.MiddleLeft;
            chromeTwitchLabel = MkLabel("Chrome · Twitch напрямую", Theme.F(9.5f), Theme.Text, Theme.Card);
            chromeTwitchLabel.TextAlign = ContentAlignment.MiddleLeft;
            chromeTwitchSwitch.Changed += delegate { ChromeTwitchSwitched(); };
            vpnCard.Controls.AddRange(new Control[] { chromeTwitchLabel, chromeTwitchSwitch });
            chromeEpicLabel = MkLabel("Epic и Google в Chrome", Theme.F(9f), Theme.Text, Theme.Card);
            chromeEpicLabel.TextAlign = ContentAlignment.MiddleLeft;
            string chromeSitesTip = "Основной прокси для витрины Epic и двух адресов Chrome: content-autofill.googleapis.com и optimizationguide-pa.googleapis.com. При включённом VPN на весь Chrome эти четыре адреса идут через основной прокси. Остальные сайты идут через VPN.";
            laneTips.SetToolTip(chromeEpicLabel, chromeSitesTip);
            laneTips.SetToolTip(chromeEpicSwitch, chromeSitesTip);
            robloxLabel = MkLabel("VPN на Roblox и Studio", Theme.F(9.5f), Theme.Text, Theme.Card);
            robloxLabel.TextAlign = ContentAlignment.MiddleLeft;
            autoServerLabel = MkLabel("Сам выбирать быстрый сервер", Theme.F(9.5f), Theme.Text, Theme.Card);
            autoServerLabel.TextAlign = ContentAlignment.MiddleLeft;
            autoServerSwitch.Checked = s.AutoServer;
            autoServerSwitch.Changed += delegate
            {
                s.AutoServer = autoServerSwitch.Checked;
                s.Save();
                NetMon.Note("сам выбирать сервер: " + (s.AutoServer ? "да" : "нет"));
                if (s.AutoServer) PingServers();
            };
            subTitleLbl = MkLabel("", Theme.F(12.5f, true), Theme.Text, Theme.Card);
            subInfoLbl = MkLabel("", Theme.F(9f), Theme.Muted, Theme.Card);
            vpnStatus = MkLabel("", Theme.F(9f), Theme.Muted, Theme.Card);
            btnSubUpdate = new FlatButton { Text = "Обновить", Font = Theme.F(9f, true) };
            btnSubPing = new FlatButton { Text = "Пинг", Font = Theme.F(9f, true) };
            btnSubEdit = new FlatButton { Text = "Изменить", Font = Theme.F(9f, true) };
            btnSubDelete = new FlatButton { Text = "Удалить", Font = Theme.F(9f, true) };
            serverList = new ServerList(k);
            btnSubUpdate.Click += delegate { if (s.SubUrl.Length > 0) LoadSubscription(s.SubUrl); };
            btnSubPing.Click += delegate { PingServers(); };
            btnSubEdit.Click += delegate { EditSubscription(); };
            btnSubDelete.Click += delegate { DeleteSubscription(); };
            epicVpnSwitch.Changed += delegate { EpicVpnSwitched(); };
            genVpnSwitch.Changed += delegate { GenVpnSwitched161(); };
            ytVpnSwitch.Changed += delegate { YtVpnSwitched(); };
            dcVpnSwitch.Changed += delegate { AppLaneSwitched("Discord", dcVpnSwitch.Checked, v => s.VpnDiscord = v); };
            tgVpnSwitch.Changed += delegate { AppLaneSwitched("Telegram", tgVpnSwitch.Checked, v => s.VpnTelegram = v); };
            codeVpnSwitch.Changed += delegate { AppLaneSwitched("VS Code", codeVpnSwitch.Checked, v => s.VpnCode = v); };
            chromeVpnSwitch.Changed += delegate { AppLaneSwitched("весь Chrome", chromeVpnSwitch.Checked, v => s.VpnChrome = v); };
            chromeEpicSwitch.Changed += delegate { AppLaneSwitched("Epic и Google в Chrome", chromeEpicSwitch.Checked, v => s.VpnChromeEpic = v,
                s.HasProxy ? "Для новых соединений с витриной Epic и двумя сервисами Google выбран основной прокси. Чтобы переоткрыть текущие соединения, перезапусти Chrome." : "Добавь основной прокси для выбранных сайтов Chrome."); };
            robloxSwitch.Changed += delegate { AppLaneSwitched("Roblox", robloxSwitch.Checked, v => s.VpnRoblox = v); };
            chatgptSwitch.Changed += delegate { AppLaneSwitched("ChatGPT", chatgptSwitch.Checked, v => s.VpnChatGpt = v); };
            serverList.SelectedIndexChanged += delegate { ServerPicked(); };
            vpnCard.Controls.AddRange(new Control[] { vpnCap, subTitleLbl, subInfoLbl, epicVpnLabel, epicVpnSwitch, genVpnLabel, genVpnSwitch, ytVpnLabel, ytVpnSwitch, dcVpnLabel, dcVpnSwitch, tgVpnLabel, tgVpnSwitch, codeVpnLabel, codeVpnSwitch, chromeVpnLabel, chromeVpnSwitch, chromeEpicLabel, chromeEpicSwitch, robloxLabel, robloxSwitch, chatgptLabel, chatgptSwitch, autoServerLabel, autoServerSwitch,
                btnSubUpdate, btnSubPing, btnSubEdit, btnSubDelete, serverList, vpnStatus });

            footer = MkLabel("", Theme.F(8.5f), Theme.Muted, Theme.Bg);
            logLink = new LinkLabel
            {
                Text = "Журнал", Font = Theme.F(8.5f), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2,
                BackColor = Theme.Bg, AutoSize = false, TextAlign = ContentAlignment.TopRight, LinkBehavior = LinkBehavior.HoverUnderline
            };
            logLink.LinkClicked += delegate { OpenLog(); };
            netLink = new LinkLabel
            {
                Text = "Интернет", Font = Theme.F(8.5f), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2,
                BackColor = Theme.Bg, AutoSize = false, TextAlign = ContentAlignment.TopRight, LinkBehavior = LinkBehavior.HoverUnderline
            };
            netLink.LinkClicked += delegate { OpenNetLog(); };
            histLink = new LinkLabel
            {
                Text = "История", Font = Theme.F(8.5f), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2,
                BackColor = Theme.Bg, AutoSize = false, TextAlign = ContentAlignment.TopRight, LinkBehavior = LinkBehavior.HoverUnderline
            };
            histLink.LinkClicked += delegate { OpenHistory(); };
            updLink = new LinkLabel
            {
                Text = "v" + Updater.Version + " · Обновить", Font = Theme.F(8.5f), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2,
                BackColor = Theme.Bg, AutoSize = false, TextAlign = ContentAlignment.TopRight, LinkBehavior = LinkBehavior.HoverUnderline
            };
            updLink.LinkClicked += delegate { UpdateClicked(); };
            keyLink = new LinkLabel
            {
                Text = "Выдать ключ", Font = Theme.F(8.5f), LinkColor = Theme.Accent, ActiveLinkColor = Theme.Accent2,
                BackColor = Theme.Bg, AutoSize = false, TextAlign = ContentAlignment.TopRight, LinkBehavior = LinkBehavior.HoverUnderline,
                Visible = License.IsOwner
            };
            keyLink.LinkClicked += delegate { IssueKey(); };

            Controls.AddRange(new Control[] { trafficReadout, resetTraffic, title, subtitle, power, powerVpn, powerCap, powerVpnCap, stateLabel, stateHint, warnHost, ipCard, proxyCard, gearLabel, gearSwitch, trafficLabel, trafficSwitch, payOnlyLabel, payOnlySwitch, epicApiVpnLabel, epicApiVpnSwitch, hoyoApiProxyLabel, hoyoApiProxySwitch, autoIpLabel, autoIpSwitch, payStaticLabel, payStaticSwitch, btnNewPurchase, btnGameRestart, btnGenReset, btnClearCache, btnNetReset, btnFullOff, footer, logLink, netLink, histLink, updLink, keyLink, vpnCard });
            vpnCard.Controls.AddRange(new Control[] { allSwitch, allLabel, allHint });
            allSwitch.Changed += delegate { AppLaneSwitched("весь ПК", allSwitch.Checked, v => s.VpnAll = v); };
            Controls.AddRange(new Control[] { connectionTab, toolsTab, btnLanes, btnRepair, btnRollback, btnCustomApps, btnGenshinCheck, btnReport });
            resetTraffic.Click += async delegate { await ResetTrafficSession(); };
            laneTips.SetToolTip(trafficReadout, "Основной украинский прокси: отправка + получение. Оценка ядра может отличаться от учёта провайдера.");
            btnCustomApps.Click += delegate { EditCustomApps(); };
            btnGenshinCheck.Click += async delegate { await CheckGenshin(); };
            btnReport.Click += async delegate { await SaveDiagnosticReport(); };
            foreach (var label in laneSummaries) { vpnCard.Controls.Add(label); label.Click += delegate { ShowLaneStatus(); }; }
            btnLanes.Click += delegate { ShowLaneStatus(); };
            btnRepair.Click += async delegate { await RepairConnection(); };
            btnRollback.Click += delegate { RollbackPatch(); };
            foreach (var dot in laneDots) { vpnCard.Controls.Add(dot); dot.Click += delegate { ShowLaneStatus(); }; }
            try { btnRollback.Text = "Откатить на " + LocalRollback.Validate(LocalRollback.CandidatePath, Updater.Version); }
            catch { btnRollback.Enabled = false; }
            connectionTab.Click += delegate { toolsView = false; LayoutAll(lastWarningHeight); };
            toolsTab.Click += delegate { toolsView = true; LayoutAll(lastWarningHeight); };
            btnSubEdit.Primary = true;
            AutoScroll = true;
            LoadServers();

            poll.Tick += delegate { RefreshState(); };
            LayoutAll(0);
            ShowProxy();
            RefreshState();
            // The proxy moves to a new exit IP every so often, so keep an eye on it while it is on.
            ipTimer.Tick += delegate { if (EpicActive() && !busy && !ipBusy && btnCheck.Enabled) CheckIp(true); };
            statsTimer.Tick += delegate { UpdateTraffic(); };
            healthTimer.Tick += delegate { HealthTick(); CheckLanes(false); };
            netTimer.Tick += async delegate
            {
                if (netBusy) return;
                netBusy = true;
                await Task.Run(() => NetMon.Sample());
                netBusy = false;
            };
#if !PREVIEW
            Shown += delegate { ClearDeadSystemProxy(); };
            Shown += delegate
            {
                // After a reboot nothing runs: the big button counts as off, and the app lanes come back on their own.
                if (!Bridge.Running && (s.EpicOn || AppLanesOn())) RestartChain(true);
                else if (Bridge.Running && !UpgradeSafety162.IsCurrentChain(s.ChainVer) && !GameRunning())
                {
                    NetMon.Note("применяю правила новой версии " + Updater.Version);
                    RestartChain();
                }
            };
#endif
            Shown += delegate { poll.Start(); ipTimer.Start(); statsTimer.Start(); healthTimer.Start(); netTimer.Start(); NetMon.Note("приложение открыто"); CheckIp(false); CheckUpdateQuietly(); };
            FormClosed += delegate { laneTips.Dispose(); poll.Stop(); ipTimer.Stop(); statsTimer.Stop(); healthTimer.Stop(); netTimer.Stop(); shuttingDown = true; Core.ClosePings(); NetMon.Note("приложение закрыто"); };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.DarkTitle(Handle);
        }

        void LayoutAll(int warnHeight)
        {
            lastWarningHeight = warnHeight;
            SuspendLayout();
            AutoScrollPosition = Point.Empty;
            AutoScrollMinSize = new Size(Sc(1000), Sc(800));
            var area = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Min(Sc(1000), area.Width - 40), Math.Min(Sc(800), area.Height - 80));
            title.SetBounds(Sc(24), Sc(16), Sc(300), Sc(38));
            subtitle.SetBounds(Sc(26), Sc(54), Sc(360), Sc(22));
            updLink.SetBounds(Sc(810), Sc(25), Sc(164), Sc(22));
            keyLink.SetBounds(Sc(650), Sc(25), Sc(140), Sc(22));
            connectionTab.SetBounds(Sc(20), Sc(92), Sc(180), Sc(36));
            toolsTab.SetBounds(Sc(208), Sc(92), Sc(192), Sc(36));
            connectionTab.Primary = !toolsView; toolsTab.Primary = toolsView;
            connectionTab.Invalidate(); toolsTab.Invalidate();
            Control[] connection = { power, powerVpn, powerCap, powerVpnCap, stateLabel, stateHint, trafficReadout, resetTraffic, ipCard, proxyCard };
            Control[] settings = { gearLabel, gearSwitch, trafficLabel, trafficSwitch, payOnlyLabel, payOnlySwitch, epicApiVpnLabel, epicApiVpnSwitch, hoyoApiProxyLabel, hoyoApiProxySwitch, autoIpLabel, autoIpSwitch, payStaticLabel, payStaticSwitch, btnNewPurchase, btnGameRestart, btnGenReset, btnClearCache, btnNetReset, btnFullOff };
            foreach (var c in connection) c.Visible = !toolsView;
            foreach (var c in settings) c.Visible = toolsView;
            btnLanes.Visible = btnRepair.Visible = btnRollback.Visible = btnCustomApps.Visible = btnGenshinCheck.Visible = btnReport.Visible = toolsView;
            power.SetBounds(Sc(80), Sc(146), Sc(96), Sc(96));
            powerVpn.SetBounds(Sc(244), Sc(146), Sc(96), Sc(96));
            powerCap.SetBounds(Sc(60), Sc(250), Sc(136), Sc(22));
            powerVpnCap.SetBounds(Sc(224), Sc(250), Sc(136), Sc(22));
            stateLabel.SetBounds(Sc(20), Sc(280), Sc(380), Sc(26));
            stateHint.SetBounds(Sc(24), Sc(312), Sc(372), Sc(40));
            trafficReadout.SetBounds(Sc(24), Sc(354), Sc(295), Sc(24));
            resetTraffic.SetBounds(Sc(326), Sc(350), Sc(74), Sc(27));
            warnHost.AutoScroll = false;
            warnHost.SetBounds(Sc(20), Sc(380), Sc(394), Math.Min(warnHeight, Sc(74)));
            warnHost.Visible = !toolsView && warnHeight > 0;
            ipCard.SetBounds(Sc(20), Sc(466), Sc(380), Sc(136));
            proxyCard.SetBounds(Sc(20), Sc(614), Sc(380), Sc(156));
            Label[] options = { gearLabel, trafficLabel, payOnlyLabel, autoIpLabel, payStaticLabel, epicApiVpnLabel, hoyoApiProxyLabel };
            ToggleSwitch[] switches = { gearSwitch, trafficSwitch, payOnlySwitch, autoIpSwitch, payStaticSwitch, epicApiVpnSwitch, hoyoApiProxySwitch };
            for (int i = 0; i < options.Length; i++) {
                options[i].SetBounds(Sc(26), Sc(150 + i * 35), Sc(310), Sc(35));
                switches[i].SetBounds(Sc(358), Sc(158 + i * 35), Sc(36), Sc(18));
            }
            FlatButton[] actions = { btnRepair, btnLanes, btnCustomApps, btnGenshinCheck, btnReport, btnRollback, btnNewPurchase, btnGameRestart, btnGenReset, btnClearCache, btnNetReset, btnFullOff };
            for (int i = 0; i < actions.Length; i++) { actions[i].BackColor = Theme.Bg; actions[i].SetBounds(Sc(20), Sc(436 + i * 29), Sc(380), Sc(25)); }
            footer.SetBounds(Sc(422), Sc(768), Sc(302), Sc(24));
            histLink.SetBounds(Sc(740), Sc(768), Sc(70), Sc(24));
            netLink.SetBounds(Sc(816), Sc(768), Sc(80), Sc(24));
            logLink.SetBounds(Sc(902), Sc(768), Sc(76), Sc(24));
            vpnCard.SetBounds(Sc(420), Sc(92), Sc(560), Sc(664));
            vpnCap.Text = "ПОДПИСКА И ПРИЛОЖЕНИЯ";
            vpnCap.SetBounds(Sc(22), Sc(18), Sc(500), Sc(18));
            subTitleLbl.SetBounds(Sc(22), Sc(44), Sc(516), Sc(30));
            subInfoLbl.SetBounds(Sc(22), Sc(78), Sc(516), Sc(22));
            Label[] apps = { epicVpnLabel, genVpnLabel, ytVpnLabel, dcVpnLabel, tgVpnLabel, codeVpnLabel, chromeVpnLabel, chromeEpicLabel, robloxLabel, chatgptLabel };
            ToggleSwitch[] toggles = { epicVpnSwitch, genVpnSwitch, ytVpnSwitch, dcVpnSwitch, tgVpnSwitch, codeVpnSwitch, chromeVpnSwitch, chromeEpicSwitch, robloxSwitch, chatgptSwitch };
            string[] names = { "Epic · оплата", "Genshin · вход и капча", "YouTube · браузер", "Discord", "Telegram", "VS Code", "Chrome · все сайты", "Epic + Google · прокси", "Roblox и Studio", "ChatGPT · приложение" };
            for (int i = 0; i < apps.Length; i++) {
                int x = 22 + (i % 2) * 270, y = 162 + (i / 2) * 44;
                apps[i].Text = names[i];
                apps[i].Font = Theme.F(10f);
                apps[i].SetBounds(Sc(x), Sc(y), Sc(180), Sc(28));
                laneSummaries[i].SetBounds(Sc(x), Sc(y + 24), Sc(242), Sc(19));
                laneDots[i].SetBounds(Sc(x + 182), Sc(y), Sc(20), Sc(28));
                toggles[i].SetBounds(Sc(x + 206), Sc(y + 5), Sc(36), Sc(18));
            }
            allLabel.SetBounds(Sc(22), Sc(110), Sc(450), Sc(26));
            allSwitch.SetBounds(Sc(500), Sc(114), Sc(36), Sc(18));
            allHint.SetBounds(Sc(22), Sc(139), Sc(510), Sc(20));
            autoServerLabel.Text = "Автовыбор сервера";
            chromeTwitchLabel.SetBounds(Sc(22), Sc(389), Sc(196), Sc(28));
            chromeTwitchSwitch.SetBounds(Sc(228), Sc(394), Sc(36), Sc(18));
            autoServerLabel.SetBounds(Sc(292), Sc(389), Sc(190), Sc(28));
            autoServerSwitch.SetBounds(Sc(500), Sc(394), Sc(36), Sc(18));
            FlatButton[] buttons = { btnSubUpdate, btnSubPing, btnSubEdit, btnSubDelete };
            for (int i = 0; i < buttons.Length; i++) buttons[i].SetBounds(Sc(22 + i * 131), Sc(426), Sc(123), Sc(36));
            serverList.SetBounds(Sc(14), Sc(474), Sc(532), Sc(128));
            vpnStatus.SetBounds(Sc(22), Sc(612), Sc(516), Sc(42));
            ResumeLayout(false);
        }

        List<Warning> CollectWarnings()
        {
            var list = new List<Warning>();
            if (!Bridge.Installed)
                list.Add(new Warning { Key = "nobridge", Text = "В сборке отсутствует сетевой модуль — скачай обновление заново", Color = Theme.Bad });
            if (EpicActive() && GearUp.GrabsEpic())
                list.Add(new Warning { Key = "gearup", Text = "GearUP запущен и перехватывает Эпик", Button = "На паузу", Color = Theme.Warn, Fix = PauseGearUp });
            if (SystemProxyOn())
                list.Add(new Warning { Key = "sysproxy", Text = "Включён системный прокси Windows — Эпик пойдёт мимо", Button = "Выключить", Color = Theme.Warn, Fix = DisableSystemProxy });
            if (Bridge.Running && Core.Installed && !Core.Running && !busy)
                list.Add(new Warning { Key = "core", Text = "Ядро для Эпика остановилось", Button = "Запустить", Color = Theme.Bad, Fix = () => RestartChain() });
            // Dima's PC was blocked by Epic after 100+ purchases in a day.
            if (proxyOut)
                list.Add(new Warning { Key = "proxyout", Text = "Шлюз прокси отклонил данные для входа. Проверь логин и пароль.", Color = Theme.Bad });
            foreach (var w in SubWarnings()) list.Add(w);
            if (s.CustomRulesError.Length > 0) list.Add(new Warning { Key = "custom-rules", Text = "Ошибка списка своих приложений. Открой настройки приложений.", Color = Theme.Bad });
            if ((EpicVpnOn() || AppLanesOn()) && !Bridge.Running && !networkBusy)
                list.Add(new Warning { Key = "bridge-down", Text = "VPN выбран, но перехват трафика остановлен", Button = "Запустить", Color = Theme.Bad, Fix = () => RestartChain(true) });
            if (vpnHealthWarning.Length > 0)
                list.Add(new Warning { Key = "vpn-health:" + vpnHealthWarning, Text = vpnHealthWarning, Color = Theme.Warn });
            var selSrv = SelectedServer();
            if (selSrv != null && EpicVpnOn() && IsRussianServer(selSrv.Name))
                list.Add(new Warning { Key = "rusrv", Text = "Выбран российский сервер (" + selSrv.Name + ") — Эпик увидит Россию. Выбери другой справа", Color = Theme.Bad });
            return list;
        }

        void RenderWarnings(List<Warning> list)
        {
            string key = string.Join(",", list.Select(w => w.Key).ToArray());
            if (key == warnKey) return;
            warnKey = key;
            var old = warnHost.Controls.Cast<Control>().ToList();
            warnHost.Controls.Clear();
            warnHost.ResetScroll();
            foreach (var c in old) c.Dispose();
            int y = 0;
            foreach (var w in list)
            {
                var row = new WarnRow(w.Text, w.Button, w.Color, k);
                var fix = w.Fix;
                if (row.Btn != null && fix != null)
                    row.Btn.Click += delegate { fix(); warnKey = null; RefreshState(); };
                row.SetBounds(0, y, Sc(380), Sc(54));
                warnHost.Controls.Add(row);
                y += Sc(54) + Sc(8);
            }
            warnHost.SetContentHeight(list.Count == 0 ? 0 : y - Sc(8));
            LayoutAll(list.Count == 0 ? 0 : y - Sc(8));
        }

        void RefreshState()
        {
            RenderLaneDots();
            bool on = EpicActive();
            if (power.On != on) { power.On = on; power.Invalidate(); }
            bool vpnOn = EpicVpnOn() && Bridge.Running && Core.Running && !networkBusy;
            if (powerVpn.On != vpnOn) { powerVpn.On = vpnOn; powerVpn.Invalidate(); }
            powerCap.ForeColor = on ? Theme.Accent : Theme.Muted;
            powerVpnCap.ForeColor = vpnOn ? Theme.Accent : Theme.Muted;
            SetText(powerCap, on ? "ПРОКСИ · ВКЛ" : "ПРОКСИ · выкл");
            SetText(powerVpnCap, vpnOn ? "VPN · ВКЛ" : "VPN · выкл");
            SetText(stateLabel, on ? "Прокси подключён" : "Прокси отключён");
            stateLabel.ForeColor = on ? Theme.Accent : Theme.Muted;
            string lanes = Bridge.Running && Core.Running && AppLanesOn() ? AppLanesText() : "";
            string hint = on ? (lanes.Length > 0 ? "Эпик через прокси; через VPN: " + lanes : "Эпик идёт через прокси")
                             : lanes.Length > 0 ? "Прокси для Эпика выключен; через VPN: " + lanes
                             : "Нажми на кнопку, чтобы включить прокси для Эпика";
            if (on && s.GearUpPaused) hint = "GearUP на паузе — вернётся, когда выключишь";

            if (networkBusy) hint = "Применяю сетевые настройки…";
            else if (EpicVpnOn() || AppLanesOn()) hint += "; выход VPN: " + vpnExitSummary;
            SetText(stateHint, hint);
            RenderWarnings(CollectWarnings());
        }

        static void SetText(Control c, string text)
        {
            if (c.Text != text) c.Text = text;
        }

        async void Toggle()
        {
            if (busy) return;
            if (!Bridge.Installed) { Msg("В сборке отсутствует сетевой модуль. Скачай VPN Proxy заново."); return; }
            bool turnOn = !EpicActive();
            if (turnOn && !s.HasProxy) { Msg("Сначала вставь прокси (кнопка «Вставить новый прокси»)."); return; }
            busy = true;
            power.SetBusy(true);
            bool resumeGearUp = !turnOn && s.GearUpPaused;
            bool pauseOption = s.PauseGearUp;
            bool pausedGearUp = false, gearUpBack = false;
            string err = null;
            s.EpicOn = turnOn;
            try
            {
                if (turnOn && pauseOption && GearUp.Running)
                {
                    await Task.Run(() => GearUp.Close());
                    pausedGearUp = true;
                }
                err = await RebuildChain(true, true, true);
                if (resumeGearUp) gearUpBack = await Task.Run(() => GearUp.Start());
            }
            catch (Exception ex) { err = ex.Message; }
            if (err != null) { s.EpicOn = !turnOn; }
            if (pausedGearUp || resumeGearUp)
            {
                s.GearUpPaused = pausedGearUp;
                try { s.Save(); } catch (Exception ex) { Notify("Настройки не сохранены: " + ex.Message); }
            }
            power.SetBusy(false);
            busy = false;
            warnKey = null;
            RefreshState();
            if (err != null) Msg(err);
            else if (resumeGearUp && !gearUpBack) Msg("Не нашёл GearUP, чтобы запустить его обратно. Открой его сам.");
            if (turnOn && err == null) { await ResetTrafficSession(); CheckIp(false); }
        }

        bool HasServers() { return servers.Count > 0 && Core.Installed; }
        bool EpicVpnOn() { return s.VpnEpic && HasServers(); }
        bool GenLaneOn() { return s.GenshinCaptureEnabled && HasServers(); }
        // The big button state. ProxyBridge may also be running just for the app lanes.
        bool EpicActive() { return Bridge.Running && s.EpicOn; }
        bool AppLanesOn() { return s.CustomRules.Any(r => r.Mode != "direct") || HasServers() && (s.VpnAll || s.VpnGenshin || s.VpnYouTube || s.VpnDiscord || s.VpnTelegram || s.VpnCode || s.VpnChrome || s.VpnChromeEpic || s.VpnRoblox || s.VpnChatGpt); }

        string AppLanesText()
        {
            if (s.VpnAll) return "весь ПК";
            var parts = new List<string>();
            if (s.VpnGenshin) parts.Add("вход в Геншин");
            if (s.VpnYouTube) parts.Add("YouTube");
            if (s.VpnDiscord) parts.Add("Discord");
            if (s.VpnTelegram) parts.Add("Telegram");
            if (s.VpnCode) parts.Add("VS Code");
            if (s.VpnChrome) parts.Add("Chrome");
            if (s.VpnChromeEpic) parts.Add("Эпик в Chrome");
            if (s.VpnRoblox) parts.Add("Roblox");
            if (s.VpnChatGpt) parts.Add("ChatGPT");
            return string.Join(", ", parts.ToArray());
        }

        VpnServer SelectedServer()
        {
            if (servers.Count == 0) return null;
            return servers.FirstOrDefault(x => x.Name == s.VpnServer) ?? servers[0];
        }

        // Runs off the UI thread with one snapshot for BOTH Xray and ProxyBridge.
        static string CompatibleChainProfile(Settings cfg, bool viaCore) { return Bridge.CompatibleProfile(Bridge.CreateProfile(cfg, viaCore)); }

        string StartChain(Settings cfg, VpnServer server, bool restartBridge, bool hotRouting = false, bool allowStart = false)
        {
            try { UpgradeSafety162.RequireClosedGameForMigration(cfg.ChainVer); }
            catch (Exception ex) { return ex.Message; }
            if (cfg.CustomRulesError.Length > 0) return "Исправь список своих приложений перед применением сети.";
            if (cfg.VpnAll && (server == null || !Core.Installed)) return "Для режима всего ПК нужны VPN-ядро и выбранный сервер.";
            bool lanes = cfg.CustomRules.Any(r => r.Mode != "direct") || server != null && (cfg.VpnAll || cfg.VpnGenshin || cfg.VpnYouTube || cfg.VpnDiscord || cfg.VpnTelegram || cfg.VpnCode || cfg.VpnChrome || cfg.VpnChromeEpic || cfg.VpnRoblox || cfg.VpnChatGpt);
            if (!cfg.EpicOn && !lanes)
            {
                Bridge.Stop();
                Core.Stop();
                return null;
            }
            bool viaCore = Core.Installed;
            if (hotRouting)
            {
                bool ready = viaCore && Core.Running && Bridge.Running && UpgradeSafety162.IsCurrentChain(cfg.ChainVer);
                // Settings-only changes cannot restart networking. The main power button may cold-start it.
                if (!ready && !allowStart)
                    return "Состояние сети изменилось. Выполни «Починить соединение», затем повтори переключение.";
                if (ready)
                {
                    var desired = Core.CreateConfig(cfg, server);
                    string current = File.Exists(Bridge.ProfilePath) ? File.ReadAllText(Bridge.ProfilePath, Encoding.UTF8) : null;
                    string profile = current == null ? null : Bridge.CompatibleProfile(Bridge.CreateProfileForRouting(cfg, current));
                    if (current != null && current == profile && HotRouting.CanApply(desired))
                    {
                        string error = HotRouting.Apply(desired);
                        if (error == null) NetMon.Note("Маршруты обновлены без перезапуска соединений");
                        return error;
                    }
                    return "Состояние сети изменилось. Выполни «Починить соединение», затем повтори переключение.";
                }
            }
            // Validate before stopping anything, then install that same snapshot.
            string preparedProfile = CompatibleChainProfile(cfg, viaCore);
            if (viaCore && !Core.ValidGroup(cfg, server)) return "Ядро не приняло настройки группы VPN. Действующее соединение сохранено.";
            Bridge.Stop();
            if (viaCore)
            {
                Core.Start(cfg, server);
                HotRouting.ResetBaseline();
                if (!Core.WaitReady(Core.Port, 5000)) return "VPN-ядро не запустилось.\n\n" + Core.LogTail(8);
            }
            else Core.Stop();
            if (restartBridge || !Bridge.Running)
            {
                Bridge.StartPrepared(preparedProfile);

            }
            if (!Bridge.Running) return "ProxyBridge не запустилась.\n\n" + Bridge.LogTail(12);
            NetMon.Note("правила применены: VPN " + (server == null ? "без сервера" : server.Name) + "; VS Code=" + cfg.VpnCode + "; Epic=" + cfg.EpicOn);
            return null;
        }

        // All entry points share this gate. A request made during another request is queued,
        // never discarded. Snapshot the latest desired settings AFTER acquiring the gate.
        async Task<string> RebuildChain(bool restartBridge, bool allowStart, bool hotRouting = false)
        {
            await networkGate.WaitAsync();
            try
            {
                if (shuttingDown || IsDisposed) return null;
                if (!allowStart && !Bridge.Running) return null;
                networkBusy = true;
                networkRevision++;
                vpnExitSummary = "проверяется после изменения";
                var cfg = s.Snapshot();
                var server = HasServers() ? SelectedServer() : null;
                string err = await Task.Run(() => StartChain(cfg, server, restartBridge, hotRouting, allowStart));
                if (err == null)
                {
                    s.ChainVer = Updater.Version;
                    try { s.Save(); }
                    catch (Exception ex) { Notify("Маршруты применены, но настройки не сохранены: " + ex.Message); NetMon.Note("Ошибка сохранения настроек"); }
                }
                vpnHealthWarning = err == null ? "" : "Не удалось применить VPN: " + err;
                if (err != null) NetMon.Note(vpnHealthWarning);
                return err;
            }
            catch (Exception ex)
            {
                vpnHealthWarning = "Не удалось применить VPN: " + ex.Message;
                NetMon.Note(vpnHealthWarning);
                return vpnHealthWarning;
            }
            finally
            {
                networkBusy = false;
                networkRevision++;
                networkGate.Release();
            }
        }

        async void RestartChain(bool allowStart = false)
        {
            string err = await RebuildChain(true, allowStart);
            if (shuttingDown || IsDisposed) return;
            warnKey = null;
            RefreshState();
            if (err != null) Notify(err);
            else if (EpicActive()) CheckIp(false);
        }

        async Task ApplyProxyChange()
        {
            string err = await RebuildChain(false, false);
            if (err != null && !shuttingDown && !IsDisposed) Notify(err);
        }

        static bool GameRunning() { return Procs.Any("GenshinImpact") || Procs.Any("launcher_epic"); }

        async Task SwapOrRestart(bool vpn, bool manualServerChange = false)
        {
            bool ok = false;
            await networkGate.WaitAsync();
            try
            {
                if (shuttingDown || IsDisposed || !Bridge.Running) return;
                networkBusy = true;
                networkRevision++;
                vpnExitSummary = "проверяется после изменения";
                var cfg = s.Snapshot();
                var server = HasServers() ? SelectedServer() : null;
                ok = Core.Installed && Core.Running && await Task.Run(() => Core.HotSwap(cfg, server, vpn));
            }
            catch (Exception ex) { NetMon.Note("смена маршрута не удалась: " + ex.Message); }
            finally { networkBusy = false; networkRevision++; networkGate.Release(); }
            if (ok) return;
            if (!manualServerChange && GameRunning())
            {
                vpnHealthWarning = "Смена маршрута не удалась. Закрой игру и переподключи VPN.";
                NetMon.Note(vpnHealthWarning);
                Msg(vpnHealthWarning);
                return;
            }
            await ApplyProxyChange();
        }

        void LoadServers()
        {
            List<VpnServer> list = new List<VpnServer>();
            try { if (s.SubUrl.Length > 0 && File.Exists(Subscription.CachePath)) list = Subscription.Parse(File.ReadAllText(Subscription.CachePath, Encoding.UTF8)); }
            catch { }
            SetServers(list);
            UpdateVpnUi();
        }

        void SetServers(List<VpnServer> list)
        {
            try { list = Subscription.MergeLocal(list); }
            catch { NetMon.Note("Не удалось прочитать импортированные серверы; проверь local-servers.json"); }
            servers = list;
            suppressSelect = true;
            serverList.BeginUpdate();
            serverList.Items.Clear();
            serverList.Items.AddRange(list.Cast<object>().ToArray());
            NetMon.Note("Профилей VPN в списке: " + serverList.Items.Count + ", групп: " + list.Count(x => x.Group != null));
            var sel = SelectedServer();
            if (sel != null) serverList.SelectedItem = sel;
            serverList.EndUpdate();
            suppressSelect = false;
        }

        void UpdateVpnUi()
        {
            bool has = servers.Count > 0;
            subTitleLbl.Text = has ? (s.SubTitle.Length > 0 ? s.SubTitle : "Подписка") : "Подписка не добавлена";
            subTitleLbl.ForeColor = has ? Theme.Text : Theme.Muted;
            subInfoLbl.Text = has ? "Профилей: " + servers.Count + (string.IsNullOrEmpty(s.SubInfo) ? "" : " · " + s.SubInfo) : "Нажми «Добавить» и вставь ссылку, как в Happ";
            btnSubEdit.Text = has ? "Изменить" : "Добавить";
            btnSubPing.Enabled = btnSubDelete.Enabled = has && !subBusy;
            btnSubUpdate.Enabled = s.SubUrl.Length > 0 && !subBusy;
            btnSubEdit.Enabled = !subBusy;
            allSwitch.Enabled = has && Core.Installed;
            allSwitch.Checked = s.VpnAll && has;
            allSwitch.Invalidate();
            epicVpnSwitch.Enabled = genVpnSwitch.Enabled = ytVpnSwitch.Enabled = dcVpnSwitch.Enabled = tgVpnSwitch.Enabled = codeVpnSwitch.Enabled = chromeVpnSwitch.Enabled = chromeEpicSwitch.Enabled = robloxSwitch.Enabled = chatgptSwitch.Enabled = has && !s.VpnAll;
            epicVpnSwitch.Checked = s.VpnEpic && has;
            genVpnSwitch.Checked = s.GenshinCaptureEnabled && has;
            genVpnLabel.Text = "Genshin · вход и капча";
            ytVpnSwitch.Checked = s.VpnYouTube && has;
            dcVpnSwitch.Checked = s.VpnDiscord && has;
            tgVpnSwitch.Checked = s.VpnTelegram && has;
            codeVpnSwitch.Checked = s.VpnCode && has;
            epicVpnSwitch.Invalidate();
            genVpnSwitch.Invalidate();
            ytVpnSwitch.Invalidate();
            dcVpnSwitch.Invalidate();
            tgVpnSwitch.Invalidate();
            codeVpnSwitch.Invalidate();
            chromeVpnSwitch.Checked = s.VpnChrome && has;
            chromeVpnSwitch.Invalidate();
            chromeTwitchSwitch.Checked = s.ChromeTwitchDirect;
            chromeTwitchSwitch.Enabled = has && s.VpnChrome && !s.VpnAll && !networkBusy;
            chromeTwitchLabel.ForeColor = chromeTwitchSwitch.Enabled ? Theme.Text : Theme.Muted;
            chromeEpicSwitch.Checked = s.VpnChromeEpic && has;
            chromeEpicSwitch.Invalidate();
            robloxSwitch.Checked = s.VpnRoblox && has;
            robloxSwitch.Invalidate();
            chatgptSwitch.Checked = s.VpnChatGpt && has;
            chatgptSwitch.Invalidate();
            epicVpnLabel.ForeColor = genVpnLabel.ForeColor = ytVpnLabel.ForeColor = dcVpnLabel.ForeColor = tgVpnLabel.ForeColor = codeVpnLabel.ForeColor = chromeVpnLabel.ForeColor = chromeEpicLabel.ForeColor = robloxLabel.ForeColor = chatgptLabel.ForeColor = has ? Theme.Text : Theme.Muted;
            serverList.Visible = has;
            var sv = SelectedServer();
            if (subBusy) { }
            else if (!Core.Installed) { vpnStatus.Text = "Нет VPN-ядра в папке core"; vpnStatus.ForeColor = Theme.Bad; }
            else if (!has) { vpnStatus.Text = ""; }
            else if (!s.VpnAll && !s.VpnEpic && !s.VpnGenshin && !s.VpnYouTube && !s.VpnDiscord && !s.VpnTelegram && !s.VpnCode && !s.VpnChrome && !s.VpnChromeEpic && !s.VpnRoblox && !s.VpnChatGpt) { vpnStatus.Text = "VPN выключен: Эпик идёт в прокси напрямую"; vpnStatus.ForeColor = Theme.Muted; }
            else
            {
                var parts = new List<string>();
                if (s.VpnEpic) parts.Add("Эпик");
                if (s.VpnGenshin) parts.Add("вход в Геншин");
                if (s.VpnYouTube) parts.Add("YouTube");
                if (s.VpnDiscord) parts.Add("Discord");
                if (s.VpnTelegram) parts.Add("Telegram");
                if (s.VpnCode) parts.Add("VS Code");
                if (s.VpnChrome) parts.Add("Chrome");
                if (s.VpnChromeEpic) parts.Add("Эпик в Chrome");
                if (s.VpnRoblox) parts.Add("Roblox");
                if (s.VpnChatGpt) parts.Add("ChatGPT");
                vpnStatus.Text = (s.VpnAll ? "Весь ПК" : string.Join(", ", parts.ToArray())) + " → " + sv.Name;
                vpnStatus.ForeColor = Theme.Text;
            }
            footer.Text = has && s.VpnEpic ? "Happ можно выключить, VPN уже внутри" : "Без VPN оплата может не открыться";
        }

        void SetSubBusy(bool b, string text)
        {
            subBusy = b;
            if (text != null) { vpnStatus.Text = text; vpnStatus.ForeColor = Theme.Muted; }
            UpdateVpnUi();
        }

        ContextMenuStrip subscriptionMenu;
        void EditSubscription()
        {
            if (subscriptionMenu != null) { subscriptionMenu.Show(btnSubEdit, new Point(0, btnSubEdit.Height)); return; }
            var menu = SubscriptionMenu.Create(this);
            subscriptionMenu = menu;
            menu.Items.Add("Ссылка на подписку", null, (sender, e) => EditSubscriptionUrl());
            menu.Items.Add("Импорт JSON из Happ", null, async (sender, e) =>
            {
                using (var dlg = new OpenFileDialog { Filter = "JSON из Happ (*.json;*.txt)|*.json;*.txt|Все файлы (*.*)|*.*", Title = "Импорт сервера из Happ" })
                {
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        var added = Subscription.ImportJson(File.ReadAllText(dlg.FileName, Encoding.UTF8));
                        s.VpnServer = added[0].Name;
                        s.Save();
                        LoadServers();
                        if (Bridge.Running) await ApplyProxyChange();
                        NetMon.Note("Импортирован JSON-сервер: " + added[0].Name);
                        Msg("Сервер добавлен и выбран. Включи VPN для нужных приложений.");
                    }
                    catch (Exception ex) { Msg("Импорт не выполнен: " + ex.Message); }
                }
            });
            // Keep the menu alive through modal dialogs and ToolStrip mouse-event unwinding.
            menu.Show(btnSubEdit, new Point(0, btnSubEdit.Height));
        }

        void EditSubscriptionUrl()
        {
            string url = InputDialog.Ask(this, "Подписка VPN", "Вставь ссылку на подписку — ту же, что добавлял в Happ.", s.SubUrl, k);
            if (url == null) return;
            url = url.Trim();
            if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) { Msg("Нужна ссылка вида https://…"); return; }
            LoadSubscription(url);
        }

        async void LoadSubscription(string url)
        {
            if (subBusy) return;
            SetSubBusy(true, "Загружаю подписку (до 30 секунд)…");
            string title = "", info = "", body = null, err = null;
            List<VpnServer> list = null;
            bool restart = false;
            try
            {
                var download = Task.Run(() =>
                {
                    body = Subscription.Fetch(url, out title, out info);
                    list = Subscription.Parse(body);
                    if (list.Count == 0) throw new InvalidDataException("В подписке нет поддерживаемых серверов.");
                });
                if (await Task.WhenAny(download, Task.Delay(30000)) != download)
                {
                    // A late worker cannot write the cache, settings or UI. Observe its exception.
                    download.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        throw new TimeoutException("Сервер подписки не завершил ответ за отведённое время. Попробуй обновить позже.");
                }
                await download;
                if (shuttingDown || IsDisposed) return;
                var old = SelectedServer();
                string oldConfig = old == null ? "" : Json.Write(old.SubscriptionProfile());
                string temp = Subscription.CachePath + ".new";
                File.WriteAllText(temp, body, new UTF8Encoding(false));
                if (File.Exists(Subscription.CachePath)) File.Replace(temp, Subscription.CachePath, Subscription.CachePath + ".bak");
                else File.Move(temp, Subscription.CachePath);
                s.SubUrl = url;
                s.SubTitle = title.Length > 0 ? title : new Uri(url).Host;
                s.SubInfo = info;
                s.SubUpdated = DateTime.Now.Ticks;
                s.Save();
                SetServers(list);
                var now = SelectedServer();
                restart = Bridge.Running && (EpicVpnOn() || AppLanesOn()) && now != null &&
                    (old == null || now.Name != old.Name || Json.Write(now.SubscriptionProfile()) != oldConfig || !Core.Running);
            }
            catch (Exception ex)
            {
                // Never log URLs or server credentials from exception messages.
                err = ex is TimeoutException ? ex.Message : "Не удалось получить или сохранить подписку. Сохранённые серверы доступны.";
                NetMon.Note("Обновление подписки: " + ex.GetType().Name);
            }
            finally
            {
                subBusy = false;
                if (!shuttingDown && !IsDisposed) SetSubBusy(false, null);
            }
            if (shuttingDown || IsDisposed) return;
            if (err != null)
            {
                vpnStatus.Text = err;
                vpnStatus.ForeColor = Theme.Bad;
                return;
            }
            try
            {
                if (restart) await SwapOrRestart(true);
                PingServers();
            }
            catch (Exception ex)
            {
                NetMon.Note("Применение обновлённой подписки: " + ex.GetType().Name);
                vpnStatus.Text = "Подписка обновлена, но переподключение не удалось.";
                vpnStatus.ForeColor = Theme.Bad;
            }
        }

        async void DeleteSubscription()
        {
            if (MessageBox.Show(this, "Удалить подписку и импортированные серверы? Эпик снова пойдёт в прокси без VPN.", "Подписка VPN",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            bool wasVpn = Bridge.Running && (EpicVpnOn() || AppLanesOn());
            s.SubUrl = s.SubTitle = s.SubInfo = s.VpnServer = "";
            s.VpnAll = s.VpnEpic = s.VpnGenshin = false;
            s.Save();
            try { File.Delete(Subscription.CachePath); File.Delete(Subscription.LocalPath); } catch { }
            SetServers(new List<VpnServer>());
            UpdateVpnUi();
            if (wasVpn) RestartChain();
            await Task.Yield();
        }

        async void PingServers()
        {
            if (servers.Count == 0 || !Core.Installed || subBusy) return;
            SetSubBusy(true, "Проверяю серверы…");
            var list = servers.ToList();
            foreach (var sv in list) sv.Ping = -2;
            serverList.Invalidate();
            await Task.Run(() => Core.Ping(list));
            if (shuttingDown || IsDisposed) return;
            serverList.Invalidate();
            SetSubBusy(false, null);
            PickFastest(list);
            if (Bridge.Running && Core.Installed && !Core.Running) await ApplyProxyChange();
        }

        // Moves to the fastest server only when the current one is dead or clearly slower,
        // since every move drops the connections that run through the VPN.
        async void PickFastest(List<VpnServer> list)
        {
            if (!s.AutoServer) return;
            if (Procs.Any("GenshinImpact") || Procs.Any("launcher_epic")) return; // never switch (and restart the core) under a running game
            var best = list.Where(x => x.Ping > 0 && !IsRussianServer(x.Name)).OrderBy(x => x.Ping).FirstOrDefault();
            var cur = SelectedServer();
            if (best == null || cur == null || best.Name == cur.Name) return;
            var curNow = list.FirstOrDefault(x => x.Name == cur.Name);
            int curPing = curNow != null ? curNow.Ping : -1;
            // Every move restarts connections and can crash a running game, so only a dead server is left.
            if (curPing > 0) return;
            NetMon.Note("сам выбрал сервер " + best.Name + " (" + best.Ping + " мс, было " + (curPing > 0 ? curPing + " мс" : "не отвечал") + ")");
            s.VpnServer = best.Name;
            s.Save();
            suppressSelect = true;
            serverList.SelectedItem = best;
            suppressSelect = false;
            UpdateVpnUi();
            if (Bridge.Running && (EpicVpnOn() || AppLanesOn())) await SwapOrRestart(true);
        }

        // Every minute: is the VPN server still answering? Two misses in a row and the servers get pinged again,
        // which (with auto pick on) moves to a live one. Every 6 hours the subscription is refreshed as well.
        int vpnMisses;
        VpnServer lastFailedServer;
        bool healthBusy;
        readonly SemaphoreSlim networkGate = new SemaphoreSlim(1, 1);
        bool networkBusy, shuttingDown;
        int networkRevision;
        string vpnHealthWarning = "";
        string vpnExitSummary = "ещё не проверен";
        DateTime lastAutoPing = DateTime.MinValue;
        DateTime lastAutoHeal = DateTime.MinValue;

        void RenderLaneDots()
        {
            if (shuttingDown || IsDisposed) return;
            var plan = LaneDiagnostics.Plan(s);
            bool bridge = Bridge.Running, core = Core.Running;
            for (int i=0;i<laneDots.Length;i++)
            {
                string detail;
                Color color=Theme.Muted;
                if (!plan[i].Enabled) detail="Выключено";
                else if (!bridge || !core) { detail=!bridge?"Перехват остановлен":"Ядро остановлено";color=Theme.Bad; }
                else if (laneResults==null || laneResultsRevision!=networkRevision || DateTime.Now-lastLaneCheck>TimeSpan.FromSeconds(90)) detail="Ожидает проверки";
                else { var result=laneResults[i];detail=result.Detail+" · "+result.Checked.ToString("HH:mm:ss");color=result.Ok?Theme.Good:Theme.Warn; }
                laneDots[i].ForeColor=color;
                string summary = detail;
                if (laneResults != null && laneResultsRevision == networkRevision && DateTime.Now - lastLaneCheck <= TimeSpan.FromSeconds(90) && plan[i].Enabled)
                {
                    var result = laneResults[i];
                    summary = result.Ok ? (result.Trace ? result.Detail.Split('·')[0].Trim() + " · подключено" : "Сайт отвечает") : "Нет ответа · подробнее";
                }
                laneSummaries[i].Text = summary;
                laneSummaries[i].ForeColor = color == Theme.Good ? Theme.Muted : color;
                laneTips.SetToolTip(laneSummaries[i], detail);
                laneTips.SetToolTip(laneDots[i],plan[i].Name+": "+detail+". Проверяется маршрут, не вход в аккаунт.");
            }
        }

        async void CheckLanes(bool force)
        {
            if(laneCheckBusy||networkBusy||shuttingDown||(!force&&DateTime.Now-lastLaneCheck<TimeSpan.FromSeconds(60)))return;
            laneCheckBusy=true;
            int revision=networkRevision;
            var plan=LaneDiagnostics.Plan(s.Snapshot());
            bool processes=Bridge.Running&&Core.Running;
            try
            {
                using(var slots=new SemaphoreSlim(3,3))
                {
                    await Task.WhenAll(plan.Select(async lane => {
                        await slots.WaitAsync();
                        try {
                            if(!lane.Enabled){lane.Detail="Выключено";lane.Checked=DateTime.Now;}
                            else if(!processes){lane.Detail="Перехват или ядро остановлены";lane.Checked=DateTime.Now;}
                            else await Task.Run(()=>LaneDiagnostics.Probe(lane));
                        } finally {slots.Release();}
                    }));
                }
                if(shuttingDown||IsDisposed||revision!=networkRevision)return;
                laneResults=plan;laneResultsRevision=revision;lastLaneCheck=DateTime.Now;
                RenderLaneDots();
            }
            catch(Exception ex){NetMon.Note("Проверка приложений: "+ex.Message);}
            finally {laneCheckBusy=false;}
        }

        void EditCustomApps()
        {
            try
            {
                var existing = s.CustomRules;
                bool repairingFile = s.CustomRulesError.Length > 0;
                if (repairingFile) Notify("Файл своих приложений повреждён. При сохранении создадим его резервную копию и новый список.");
                var editor = new CustomAppsEditor(existing, async rules =>
                {
                    if (networkBusy) throw new InvalidOperationException("Дождись завершения сетевой операции.");
                    CustomApps.Validate(rules, false);
                    if (repairingFile)
                    {
                        string damaged = Path.Combine(Settings.Dir, "custom-apps.json");
                        if (File.Exists(damaged)) File.Copy(damaged, damaged + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                    }
                    var candidate = s.Snapshot();
                    candidate.CustomRules = CustomApps.Snapshot(rules);
                    Core.CreateConfig(candidate, SelectedServer());
                    CompatibleChainProfile(candidate, Core.Installed);
                    var previous = CustomApps.Snapshot(s.CustomRules);
                    string oldRulesError = s.CustomRulesError;
                    s.CustomRulesError = "";
                    s.CustomRules = candidate.CustomRules;
                    string error = await RebuildChain(true, true);
                    if (error != null)
                    {
                        s.CustomRules = previous;
                        string recovery = await RebuildChain(true, true);
                        s.CustomRulesError = recovery == null ? oldRulesError : "Не подтверждено восстановление правил приложений";
                        throw new InvalidOperationException(error + (recovery == null ? "" : " / Восстановление: " + recovery));
                    }
                    Exception saveError = null;
                    try { CustomApps.Save(s.CustomRules); }
                    catch (Exception ex) { saveError = ex; }
                    if (saveError != null)
                    {
                        s.CustomRules = previous;
                        string recovery = await RebuildChain(true, true);
                        s.CustomRulesError = recovery == null ? oldRulesError : "Не подтверждено восстановление правил приложений";
                        throw new IOException("Не удалось сохранить список. " + saveError.Message + (recovery == null ? "" : " / Восстановление: " + recovery));
                    }
                    s.CustomRulesError = "";
                    RefreshState();
                });
                editor.Show(this);
            }
            catch (Exception ex) { Notify("Свои приложения: " + ex.Message); }
        }

        async Task CheckGenshin()
        {
            if (networkBusy) { Notify("Дождись применения настроек."); return; }
            btnGenshinCheck.Enabled = false;
            int revision = networkRevision;
            try
            {
                var checks = await GenshinPreflight.ProbeAsync(s.Snapshot());
                if (IsDisposed || shuttingDown) return;
                if (revision != networkRevision) { Notify("Маршруты изменились. Повтори проверку."); return; }
                preflightResults = checks;
                preflightRevision = revision;
                var window = new Form { Text = "Проверка Genshin", Width = 740, Height = 320, BackColor = Theme.Bg, ForeColor = Theme.Text, StartPosition = FormStartPosition.CenterParent };
                var output = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.F(10f), Text = string.Join(Environment.NewLine + Environment.NewLine, checks.Select(r => r.Name + Environment.NewLine + r.Detail)) };
                window.Controls.Add(output);
                window.Show(this);
            }
            catch (Exception ex) { Notify("Проверка Genshin: " + ex.Message); }
            finally { if (!IsDisposed) btnGenshinCheck.Enabled = true; }
        }

        async Task SaveDiagnosticReport()
        {
            using (var dialog = new SaveFileDialog { Title = "Сохранить отчёт", Filter = "Текстовый отчёт|*.txt", FileName = "VPNProxy-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                btnReport.Enabled = false;
                try
                {
                    var snapshot = s.Snapshot();
                    var checks = laneResultsRevision == networkRevision ? laneResults : null;
                    var gameChecks = preflightRevision == networkRevision ? preflightResults : null;
                    await Task.Run(() => Diagnostics151.SaveReport(dialog.FileName, snapshot, checks, gameChecks));
                    Notify("Отчёт сохранён. Его можно приложить к сообщению об ошибке.");
                }
                catch (Exception ex) { Notify("Не удалось сохранить отчёт: " + ex.Message); }
                finally { if (!IsDisposed) btnReport.Enabled = true; }
            }
        }

        void ShowLaneStatus()
        {
            CheckLanes(true);
            var window=new Form { Text="Маршруты приложений", Width=780, Height=510, StartPosition=FormStartPosition.CenterParent, BackColor=Theme.Bg, ForeColor=Theme.Text, MinimizeBox=false };
            var info=new Label { Dock=DockStyle.Top, Height=54, Padding=new Padding(12), Text="Проверяется HTTPS-маршрут, не авторизация или UDP/голос.", ForeColor=Theme.Muted };
            var list=new ListView { Dock=DockStyle.Fill, View=View.Details, FullRowSelect=true, BackColor=Theme.Card, ForeColor=Theme.Text };
            list.Columns.Add("Приложение",190);list.Columns.Add("Результат",430);list.Columns.Add("Время",90);
            var refresh=new Button { Text="Проверить снова", Dock=DockStyle.Bottom, Height=36 };
            refresh.Click+=delegate {CheckLanes(true);};
            window.Controls.Add(list);window.Controls.Add(info);window.Controls.Add(refresh);
            var timer=new System.Windows.Forms.Timer { Interval=500 };
            Action update=()=>{
                list.BeginUpdate();list.Items.Clear();var plan=LaneDiagnostics.Plan(s);
                for(int i=0;i<plan.Length;i++) {
                    bool fresh=laneResults!=null&&laneResultsRevision==networkRevision&&DateTime.Now-lastLaneCheck<=TimeSpan.FromSeconds(90);
                    var row=new ListViewItem(plan[i].Name);
                    row.SubItems.Add(!plan[i].Enabled?"Выключено":!Bridge.Running?"Перехват остановлен":!Core.Running?"Ядро остановлено":fresh?laneResults[i].Detail:"Проверяется…");
                    row.SubItems.Add(fresh?laneResults[i].Checked.ToString("HH:mm:ss"):"—");list.Items.Add(row);
                }
                list.EndUpdate();refresh.Enabled=!laneCheckBusy&&!networkBusy;
            };
            timer.Tick+=delegate{update();};window.FormClosed+=delegate{timer.Dispose();};update();timer.Start();window.Show(this);
        }

        public static string RepairDecision(bool bridge,bool core,bool game,bool routeOk)
        {
            if(!core)return game?"wait-game":"rebuild";
            if(!bridge)return "bridge";
            if(routeOk)return "healthy";
            return game?"wait-game":"rebuild";
        }
        static async Task<LaneCheck[]> CheckRepairRoutes(Settings snapshot)
        {
            var plan=LaneDiagnostics.Plan(snapshot);
            using(var slots=new SemaphoreSlim(3,3))
            {
                await Task.WhenAll(plan.Select(async lane=>{
                    await slots.WaitAsync();
                    try {await Task.Run(()=>LaneDiagnostics.Probe(lane));} finally {slots.Release();}
                }));
            }
            return plan;
        }
        async Task RepairConnection()
        {
            if(networkBusy||shuttingDown)return;
            btnRepair.Enabled=false;
            try {
                Notify("Проверяю соединение…");
                bool bridge=Bridge.Running, core=Core.Running;
                int revision=networkRevision;
                bool routeOk=false;
                if(bridge&&core) {
                    var results=await CheckRepairRoutes(s.Snapshot());
                    routeOk=results.All(r=>!r.Enabled||r.Ok);
                }
                if(shuttingDown||IsDisposed)return;
                if(revision!=networkRevision){Notify("Настройки изменились во время проверки — повтори проверку.");return;}
                string action=RepairDecision(bridge,core,GameRunning(),routeOk);
                if(action=="healthy") { Notify("Соединение отвечает — перезапуск не требуется.");CheckLanes(true);return; }
                if(action=="wait-game") {Notify("Для перезапуска ядра сначала закрой игру. Сеть не изменена.");return;}
                if(action=="bridge") {nextProcessRecovery=DateTime.MinValue;await RecoverProcesses();}
                else {string error=await RebuildChain(true,true);if(error!=null){Notify(error);return;}}
                int afterRevision=networkRevision;
                var after=await CheckRepairRoutes(s.Snapshot());
                if(shuttingDown||IsDisposed)return;
                if(afterRevision!=networkRevision){Notify("Настройки изменились — результаты проверки устарели.");return;}
                laneResults=after;laneResultsRevision=afterRevision;lastLaneCheck=DateTime.Now;RenderLaneDots();
                var failed=after.Where(r=>r.Enabled&&!r.Ok).Select(r=>r.Name).ToArray();
                Notify(Bridge.Running&&Core.Running&&failed.Length==0?"Маршруты включённых приложений отвечают.":"Не восстановлены: "+(failed.Length>0?string.Join(", ",failed):vpnHealthWarning));
            } catch(Exception ex){Notify("Восстановление: "+ex.Message);}
            finally {if(!IsDisposed)btnRepair.Enabled=true;}
        }

        void RollbackPatch()
        {
            if(networkBusy){Notify("Дождись завершения сетевой операции.");return;}
            if(GameRunning()){Notify("Для отката сначала закрой игру.");return;}
            try {
                string version=LocalRollback.Validate(LocalRollback.CandidatePath,Updater.Version);
                string helper=LocalRollback.Prepare(Process.GetCurrentProcess().Id,Application.ExecutablePath);
                var start=new ProcessStartInfo("powershell.exe","-NoProfile -ExecutionPolicy Bypass -File \""+helper+"\"") {UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
                using(Process.Start(start)){}
                s.ChainVer="";s.Save();NetMon.Note("Откат на подписанную версию "+version+"; настройки сохранены");
                Close();
            } catch(Exception ex){Notify("Откат не выполнен: "+ex.Message);}
        }

        DateTime nextProcessRecovery = DateTime.MinValue;
        int processRecoveryFailures;
        public static int RecoveryDelaySeconds(int failures) { return Math.Min(300, 30 * (1 << Math.Min(4, Math.Max(0, failures - 1)))); }

        async Task RecoverProcesses()
        {
            if (DateTime.Now < nextProcessRecovery) return;
            nextProcessRecovery = DateTime.Now.AddSeconds(30);
            await networkGate.WaitAsync();
            try
            {
                if (shuttingDown || IsDisposed) return;
                networkBusy = true;
                networkRevision++;
                var cfg = s.Snapshot();
                if (Bridge.Running && Core.Running) return;
                if (Core.Running)
                {
                    // A dead interceptor does not require destroying healthy core sockets.
                    if (!Bridge.Running) await Task.Run(() => Bridge.Start(cfg, true));
                }
                else
                {
                    if (GameRunning()) return;
                    var server = HasServers() ? SelectedServer() : null;
                    string error = await Task.Run(() => StartChain(cfg, server, true));
                    if (error != null) throw new InvalidOperationException(error);
                }
                processRecoveryFailures = 0;
                vpnHealthWarning = "";
                NetMon.Note("Перехват трафика восстановлен; работающее ядро сохранено");
            }
            catch (Exception ex)
            {
                processRecoveryFailures++;
                int delay = RecoveryDelaySeconds(processRecoveryFailures);
                nextProcessRecovery = DateTime.Now.AddSeconds(delay);
                vpnHealthWarning = "Перехват недоступен: " + ex.Message;
                NetMon.Note(vpnHealthWarning + "; повтор через " + delay + " с");
            }
            finally { networkBusy = false; networkRevision++; networkGate.Release(); }
        }

        async void HealthTick()
        {
            if (healthBusy || busy || subBusy || networkBusy || shuttingDown) return;
            healthBusy = true;
            int revision = networkRevision;
            var observedRoute = ConnectionJournal164.RouteForPort(s.VpnCode ? Core.CodePort : Core.ProbePort);
            var observedServer = observedRoute == HealthRoute164.Vpn ? SelectedServer() : null;
            try
            {
                bool wanted = EpicVpnOn() || AppLanesOn();
                bool gameRunning = GameRunning();
                if (wanted)
                {
                    if (!Bridge.Running || !Core.Running)
                    {
                        vpnHealthWarning = "VPN выбран, но сетевой процесс остановлен";
                        vpnExitSummary = "соединение не работает";
                        NetMon.Note(vpnHealthWarning);
                        ConnectionJournal164.Record(observedServer, observedRoute, !Core.Running ? ConnectionState164.CoreMissing : ConnectionState164.BridgeMissing);
                        await RecoverProcesses();
                        return;
                    }
                    // Probe the SAME local inbound used by Code, not the unrelated Epic proxy.
                    int port = s.VpnCode ? Core.CodePort : Core.ProbePort;
                    bool alternate = false;
                    int ms = await Task.Run(() => Net.RouteLatency(port, out alternate));
                    if (revision != networkRevision || shuttingDown || IsDisposed) return;
                    if (ms < 0)
                    {
                        var endpoint = observedRoute == HealthRoute164.Vpn ? await Task.Run(() => ConnectionJournal164.Probe(observedServer)) : EndpointState164.NotTested;
                        if (revision != networkRevision || shuttingDown || IsDisposed) return;
                        ConnectionJournal164.Record(observedServer, observedRoute, ConnectionState164.RouteFailed, -1, endpoint);
                        if (lastFailedServer != observedServer) vpnMisses = 0;
                        lastFailedServer = observedServer;
                        vpnMisses++;
                        vpnHealthWarning = "VPN-маршрут не ответил на проверку (" + vpnMisses + ")";
                        vpnExitSummary = "проверка не прошла";
                        NetMon.Note(vpnHealthWarning + "; локальный порт=" + port);
                        // Self-heal: after two misses, re-dial the SAME server by itself — what the user
                        // used to do by hand (toggle off/on). Rate-limited so a truly dead server is not hammered.
                        if (observedRoute == HealthRoute164.Vpn && !GameRunning() && vpnMisses >= 2 && DateTime.Now - lastAutoHeal > TimeSpan.FromSeconds(75))
                        {
                            lastAutoHeal = DateTime.Now;
                            ConnectionJournal164.Record(observedServer, observedRoute, ConnectionState164.RetryRequested, -1, endpoint);
                            NetMon.Note("VPN завис — сам переподключаю (" + (SelectedServer() != null ? SelectedServer().Name : "сервер") + ")");
                            RestartChain(true);
                            return;
                        }
                        // AutoServer on: if re-dialing the same server keeps failing, move to a faster/live one.
                        if (s.AutoServer && observedRoute == HealthRoute164.Vpn && !GameRunning() && vpnMisses >= 4 && DateTime.Now - lastAutoPing > TimeSpan.FromMinutes(3))
                        {
                            vpnMisses = 0;
                            lastAutoPing = DateTime.Now;
                            PingServers();
                        }
                        return;
                    }
                    vpnMisses = 0;
                    if (alternate) NetMon.Note("Первый проверочный сайт не ответил; HTTPS через тот же маршрут работает. Порт=" + port);
                    var info = await Task.Run(() => Net.Check("127.0.0.1", port, "", ""));
                    if (revision != networkRevision || shuttingDown || IsDisposed) return;
                    if (info.Ok)
                    {
                        ConnectionJournal164.Record(observedServer, observedRoute, info.CountryCode == "RU" && observedRoute == HealthRoute164.Vpn ? ConnectionState164.ExitRussia : ConnectionState164.Healthy, ms);
                        vpnExitSummary = info.CountryCode + " · " + info.Ip;
                        vpnHealthWarning = info.CountryCode == "RU" ? "Проверка VPN-маршрута показала российский IP: " + info.Ip : "";
                        NetMon.Note("проверка VPN: порт=" + port + "; IP=" + info.Ip + "; страна=" + info.CountryCode + "; отклик=" + ms + " мс");
                    }
                    else
                    {
                        ConnectionJournal164.Record(observedServer, observedRoute, ConnectionState164.ExitUnknown, ms);
                        vpnExitSummary = "отвечает, страна не определена";
                        vpnHealthWarning = "VPN отвечает, но проверить выходной IP не удалось";
                        NetMon.Note(vpnHealthWarning + "; порт=" + port);
                    }
                }
                else { vpnMisses = 0; vpnHealthWarning = ""; vpnExitSummary = "не включён"; ConnectionJournal164.Record(observedServer, observedRoute, ConnectionState164.Disabled); }
                // Monitoring above is always enabled. AutoServer controls ONLY server selection.
                if (!gameRunning && s.SubUrl.Length > 0 && s.SubUpdated >= 0 && s.SubUpdated <= DateTime.MaxValue.Ticks &&
                    DateTime.Now - new DateTime(s.SubUpdated) > TimeSpan.FromHours(6))
                {
                    NetMon.Note("обновляю подписку");
                    LoadSubscription(s.SubUrl);
                }
            }
            catch (Exception ex) { vpnHealthWarning = "Ошибка проверки VPN"; NetMon.Note(vpnHealthWarning + ": " + ex.Message); ConnectionJournal164.Record(observedServer, observedRoute, ConnectionState164.CheckError); }
            finally
            {
                healthBusy = false;
                if (!shuttingDown && !IsDisposed) { warnKey = null; RefreshState(); }
            }
        }

        // One press before each purchase: a fresh proxy IP, then Epic and Genshin restarted so they pick it up.
        async void NewPurchase()
        {
            if (busy) return;
            btnNewPurchase.Enabled = false;
            try
            {
                if (s.HasProxy && s.Port >= 10000 && s.Port <= 10999)
                {
                    lastNewIpOk = false;
                    await NewIpAsync();
                    if (!lastNewIpOk) { Msg("Не нашёл новый IP. Попробуй ещё раз."); return; }
                }
                // The new IP is already live (swapped in place). A full VPN restart only when the game is closed:
                // under a running game it cuts launcher_epic's link to Epic and Genshin closes.
                if (!GameRunning()) RestartChain();
            }
            finally { btnNewPurchase.Enabled = true; }
        }

        // Optional exact-domain route for testing Epic entitlement timeouts.
        async void EpicApiVpnSwitched()
        {
            if (epicApiVpnSwitch.Checked && !HasServers())
            {
                epicApiVpnSwitch.Checked = false;
                Notify("Сначала выбери сервер VPN.");
                return;
            }
            bool previous = s.EpicApiVpn;
            s.EpicApiVpn = epicApiVpnSwitch.Checked;
            epicApiVpnSwitch.Enabled = false;
            try
            {
                string error = await RebuildChain(true, false, true);
                if (error != null)
                {
                    s.EpicApiVpn = previous;
                    epicApiVpnSwitch.Checked = previous;
                    Notify(error);
                    return;
                }
                s.Save();
                NetMon.Note("Проверка покупок Epic через VPN: " + (s.EpicApiVpn ? "включена" : "выключена"));
            }
            catch (Exception ex) { Notify("Сохранение режима: " + ex.Message); }
            finally { if (!IsDisposed) epicApiVpnSwitch.Enabled = true; }
        }

        void RestoreHoyoApiProxySetting(bool previous, string error)
        {
            s.HoyoApiProxy = previous;
            hoyoApiProxySwitch.Checked = previous;
            // Another settings control may have saved while the route request was pending.
            try { s.Save(); }
            catch (Exception ex) { error += "\nНе удалось сохранить возврат настройки: " + ex.Message; }
            Notify(error);
        }

        // Apply only the exact SDK route; failure retains the previous setting and routing.
        async void HoyoApiProxySwitched()
        {
            bool previous = s.HoyoApiProxy;
            if (networkBusy || networkGate.CurrentCount == 0 || busy || shuttingDown)
            {
                hoyoApiProxySwitch.Checked = previous;
                Notify("Дождись завершения сетевой операции.");
                return;
            }
            if (hoyoApiProxySwitch.Checked && !s.HasProxy)
            {
                hoyoApiProxySwitch.Checked = previous;
                Notify("Сначала добавь прокси оплаты.");
                return;
            }
            if (!s.EpicOn || !Bridge.Running)
            {
                s.HoyoApiProxy = hoyoApiProxySwitch.Checked;
                try
                {
                    s.Save();
                    NetMon.Note("API HoYoverse через прокси (тест): настройка сохранена, применится с включением прокси Epic");
                }
                catch (Exception ex)
                {
                    s.HoyoApiProxy = previous;
                    hoyoApiProxySwitch.Checked = previous;
                    Notify("Не удалось сохранить режим: " + ex.Message);
                }
                return;
            }
            if (Bridge.Running && (!Core.Installed || !Core.Running || !UpgradeSafety162.IsCurrentChain(s.ChainVer)))
            {
                hoyoApiProxySwitch.Checked = previous;
                Notify("Сначала выполни «Починить соединение», затем повтори переключение.");
                return;
            }
            s.HoyoApiProxy = hoyoApiProxySwitch.Checked;
            hoyoApiProxySwitch.Enabled = false;
            bool routeApplied = false;
            try
            {
                string error = await RebuildChain(true, false, true);
                if (error != null)
                {
                    RestoreHoyoApiProxySetting(previous, error);
                    return;
                }
                routeApplied = true;
                s.Save();
                NetMon.Note("API HoYoverse через прокси (тест): " + (s.HoyoApiProxy ? "включено" : "выключено"));
            }
            catch (Exception ex)
            {
                if (!routeApplied) RestoreHoyoApiProxySetting(previous, "Не удалось применить режим: " + ex.Message);
                else Notify("Маршрут применён, но режим не сохранён: " + ex.Message);
            }
            finally { if (!IsDisposed) hoyoApiProxySwitch.Enabled = true; }
        }

        async void PayOnlySwitched()
        {
            s.PayOnly = payOnlySwitch.Checked;
            s.Save();
            NetMon.Note("Экономный режим оплаты: " + (s.PayOnly ? "да" : "нет"));

            if (Bridge.Running && Core.Installed) await ApplyProxyChange();
        }

        async void TrafficSwitched()
        {
            s.SaveTraffic = trafficSwitch.Checked;
            s.Save();
            if (Bridge.Running && Core.Installed) await ApplyProxyChange();
        }

        void RememberServer()
        {
            if (s.VpnServer.Length == 0 && SelectedServer() != null) s.VpnServer = SelectedServer().Name;
        }

        // Epic's VPN only changes how the core dials the proxy, so the core restart is enough.
        // The big VPN button mirrors the "VPN на Эпик" switch.
        void ToggleVpnButton()
        {
            if (!HasServers()) { Notify("Сначала добавь подписку VPN справа (кнопка «Добавить»)."); return; }
            epicVpnSwitch.Checked = !s.VpnEpic;
            EpicVpnSwitched();
        }

        async void EpicVpnSwitched()
        {
            s.VpnEpic = epicVpnSwitch.Checked;
            RememberServer();
            s.Save();
            UpdateVpnUi();
            NetMon.Note("VPN на Эпик " + (s.VpnEpic ? "включён" : "выключен"));
            if (Bridge.Running && Core.Installed)
            {
                SetBusy(true, "Переключаю…");
                await ApplyProxyChange();
                SetBusy(false, null);
                CheckIp(false);
            }
        }

        // Decides whether ProxyBridge captures the browsers, so both parts restart. Works with the big button off too.
        void YtVpnSwitched()
        {
            s.VpnYouTube = ytVpnSwitch.Checked;
            RememberServer();
            s.Save();
            UpdateVpnUi();
            NetMon.Note("VPN на YouTube " + (s.VpnYouTube ? "включён" : "выключен"));
            RestartChain(true);
        }

        async void ChromeTwitchSwitched()
        {
            bool previous = s.ChromeTwitchDirect;
            if (networkGate.CurrentCount == 0 || networkBusy || shuttingDown)
            {
                chromeTwitchSwitch.Checked = previous;
                return;
            }
            s.ChromeTwitchDirect = chromeTwitchSwitch.Checked;
            chromeTwitchSwitch.Enabled = false;
            try
            {
                string error = await RebuildChain(false, false, true);
                if (error != null)
                {
                    s.ChromeTwitchDirect = previous;
                    s.Save();
                    Notify(error);
                }
                else s.Save();
            }
            catch (Exception ex) { Notify("Не удалось сохранить настройку Twitch: " + ex.Message); }
            finally { if (!IsDisposed) UpdateVpnUi(); }
        }

        // Discord and Telegram go through the VPN whole, voice and calls included, whether or not the big button is on.
        void AppLaneSwitched(string name, bool on, Action<bool> set, string enabledTip = null)
        {
            set(on);
            RememberServer();
            s.Save();
            UpdateVpnUi();
            NetMon.Note("VPN на " + name + " " + (on ? "включён" : "выключен"));
            RestartChain(true);
            if (on && !s.VpnAll)
                Notify(enabledTip ?? ("Настройки применяются. Перезапусти " + name + " (для VS Code — окно целиком) — он пойдёт через VPN (" +
                    (SelectedServer() != null ? SelectedServer().Name : "сервер") + "), даже когда большая кнопка выключена."));
        }

        async void ServerPicked()
        {
            if (suppressSelect) return;
            var sv = serverList.SelectedItem as VpnServer;
            if (sv == null) return;
            if (!Core.ValidGroup(s, sv))
            {
                suppressSelect = true;
                try { serverList.SelectedItem = SelectedServer(); } finally { suppressSelect = false; }
                Msg("Ядро не приняло настройки группы VPN. Выбран прежний профиль.");
                return;
            }
            s.VpnServer = sv.Name;
            s.Save();
            UpdateVpnUi();
            NetMon.Note("выбран сервер " + sv.Name);
            if (Bridge.Running && (EpicVpnOn() || AppLanesOn()))
            {
                SetBusy(true, "Переключаю сервер…");
                await SwapOrRestart(true, manualServerChange: true);
                SetBusy(false, null);
                CheckIp(false);
            }
        }

        void ShowProxy()
        {
            if (!s.HasProxy)
            {
                proxyMain.Text = "Прокси не задан";
                proxySub.Text = "Скопируй строку из «Листов» на proxys.io";
                return;
            }
            proxyMain.Text = (s.Host.Length > 0 ? s.Host : s.HostIp) + ":" + s.Port;
            proxySub.Text = "SOCKS5 · логин " + Mask(s.User);
            ShowPay();
        }

        void ShowPay()
        {
            payLink.Text = s.HasPay ? "PayPal идёт через " + s.PayHost + ":" + s.PayPort + " · изменить"
                                    : "PayPal через основной прокси · задать отдельный";
        }

        async void EditPayProxy()
        {
            string cur = s.HasPay ? s.PayHost + ":" + s.PayPort + ":" + s.PayUser + ":" + s.PayPass : "";
            string text = InputDialog.Ask(this, "Прокси для PayPal",
                "proxys.io не пускает на PayPal, поэтому для него нужен другой прокси (например, статический от CyberYozh).\nПусто — PayPal пойдёт через основной.", cur, k);
            if (text == null) return;
            text = text.Trim();
            if (text.Length == 0)
            {
                s.PayHost = s.PayUser = s.PayPass = "";
                s.PayPort = 0;
            }
            else
            {
                string host, user, pass;
                int port;
                if (!Net.TryParseProxy(text, out host, out port, out user, out pass)) { Msg("Не понял строку. Нужен формат адрес:порт:логин:пароль"); return; }
                string h = host;
                string ip = await Task.Run(() => Net.ResolveIPv4(h));
                if (ip == null) { Msg("Не найден адрес " + host); return; }
                s.PayHost = ip;
                s.PayPort = port;
                s.PayUser = user;
                s.PayPass = pass;
            }
            s.Save();
            ShowPay();
            NetMon.Note(s.HasPay ? "PayPal через " + s.PayHost + ":" + s.PayPort : "PayPal через основной прокси");
            if (Bridge.Running && Core.Installed) await ApplyProxyChange();
        }

        static string Mask(string u)
        {
            if (string.IsNullOrEmpty(u)) return "не нужен";
            return u.Length <= 10 ? u : u.Substring(0, 7) + "…" + u.Substring(u.Length - 3);
        }

        void SetBusy(bool b, string text)
        {
            btnNewIp.Enabled = btnCheck.Enabled = btnPaste.Enabled = !b;
            if (text != null) ShowIpText(text, "", Theme.Muted);
        }

        void ShowIpText(string main, string sub, Color color)
        {
            ipMain.Text = main;
            ipMain.ForeColor = color;
            ipSub.Text = sub;
        }

        void ShowIp(IpInfo info, int port)
        {
            proxyOut = info.AuthRejected;
            if (!info.Ok && info.GatewayAccepted) { ShowIpText("Внешний IP неизвестен", info.Error, Theme.Warn); return; }
            if (!info.Ok) { ShowIpText("Не удалось проверить", info.Error, Theme.Bad); return; }
            proxyOut = false;
            currentIp = info.Ip;
            string sub = info.Ip + " · порт " + port;
            if (info.CountryCode != "UA") { ShowIpText("Другая страна: " + info.Country, sub, Theme.Bad); return; }
            string place = (info.City.Length > 0 ? info.City : info.Country) + " · " + info.Isp;
            if (info.OccupiedRegion) ShowIpText(place, sub + " · оплата не пройдёт", Theme.Bad);
            else if (info.Hosting || info.Proxy) ShowIpText(place, sub + " · похож на прокси, лучше сменить", Theme.Warn);
            else ShowIpText(place, sub + " · домашний", Theme.Text);
        }

        async void CheckIp(bool silent = false)
        {
            if (!s.HasProxy) { ShowIpText("Прокси не задан", "", Theme.Muted); return; }
            ipBusy = true;
            if (!silent) SetBusy(true, "Проверяю…");
            bool chain = Bridge.Running && Core.Installed && Core.Running;
            string h = chain ? "127.0.0.1" : s.HostIp, u = chain ? "" : s.User, pw = chain ? "" : s.Pass;
            int p = chain ? Core.Port : s.Port;
            var info = await Task.Run(() => Net.CheckTwice(h, p, u, pw));
            if (!silent) SetBusy(false, null);
            p = s.Port;
            ipBusy = false;
            if (silent && !info.Ok) return;
            // The pool moves the same port to a new exit on its own; Epic's open checkout then sees a different IP.
            if (info.Ok && EpicActive() && currentIp.Length > 0 && info.Ip != currentIp && p == currentIpPort)
            {
                NetMon.Note("прокси сам сменил IP: " + currentIp + " → " + info.Ip + " (" + info.City + " " + info.Isp + ")");
            }
            ShowIp(info, p);
            if (info.Ok) currentIpPort = p;
            AutoSwitchIfBad(info);
        }

        DateTime lastAutoSwitch = DateTime.MinValue;
        readonly ProxyTrafficCounter trafficCounter = new ProxyTrafficCounter();
        readonly SemaphoreSlim trafficGate = new SemaphoreSlim(1, 1);
        bool trafficSampling;

        static string TrafficMb(long bytes) { return (bytes / 1048576.0).ToString("0.00", new CultureInfo("ru-RU")) + " МБ"; }
        void RenderTraffic() {
            trafficReadout.Text = "За сеанс " + TrafficMb(trafficCounter.SessionBytes) + " · сегодня " + TrafficMb(s.TrafToday);
        }
        void AccountTraffic(long bytes, string generation) {
            string today = DateTime.Now.ToString("yyyyMMdd");
            bool changed = s.PayDay != today;
            if (changed) { s.PayDay = today; s.PayCount = 0; s.TrafToday = 0; }
            long delta = trafficCounter.Observe(bytes, generation);
            s.TrafToday += delta;
            if (changed || delta > 0) { s.Save(); History.Set(s.PayDay, s.PayCount, s.TrafToday); }
            RenderTraffic();
        }
        async Task ResetTrafficSession() {
            await trafficGate.WaitAsync();
            try {
                string generation = Core.ProxyCounterGeneration;
                long bytes = Core.Running ? await Task.Run(() => Core.ProxyBytes()) : -1;
                if (IsDisposed || shuttingDown || generation != Core.ProxyCounterGeneration) return;
                if (bytes < 0) { Notify("Счётчик временно недоступен. Повтори сброс."); return; }
                AccountTraffic(bytes, generation);
                trafficCounter.ResetSession();
                RenderTraffic();
            }
            catch (Exception ex) { Notify("Счётчик прокси: " + ex.Message); }
            finally { trafficGate.Release(); }
        }
        async void UpdateTraffic() {
            if (trafficSampling || busy || shuttingDown) return;
            trafficSampling = true;
            await trafficGate.WaitAsync();
            try {
                string generation = Core.ProxyCounterGeneration;
                long bytes = Core.Running ? await Task.Run(() => Core.ProxyBytes()) : -1;
                if (IsDisposed || shuttingDown || generation != Core.ProxyCounterGeneration) return;
                if (IsDisposed || shuttingDown) return;
                if (bytes < 0) { RenderTraffic(); laneTips.SetToolTip(trafficReadout, "Последние данные: счётчик сейчас недоступен."); return; }
                AccountTraffic(bytes, generation);
                laneTips.SetToolTip(trafficReadout, "Основной украинский прокси, отправка + получение. Обновлено " + DateTime.Now.ToString("HH:mm:ss"));
            }
            catch (Exception ex) { NetMon.Note("Счётчик прокси: " + ex.Message); }
            finally { trafficGate.Release(); trafficSampling = false; }
        }

        // The rotating pool changes its exit every half hour and can land on another country or an occupied region.
        // Nothing to switch to on a static proxy, so it only warns there.
        void AutoSwitchIfBad(IpInfo info)
        {
            if (!s.AutoIp || !EpicActive() || busy || ipBusy || !info.Ok || info.SafeForPayment) return;
            if (s.Port < 10000 || s.Port > 10999) return;
            if ((DateTime.Now - lastAutoSwitch).TotalSeconds < 120) return;
            lastAutoSwitch = DateTime.Now;
            NewIp();
        }

        // Every proxys.io port is its own sticky session, so "another IP" means another port from the same list of 100.
        bool lastNewIpOk;

        void NewIp() { var t = NewIpAsync(); }

        async Task NewIpAsync()
        {
            if (!s.HasProxy) return;
            SetBusy(true, "Ищу другой IP…");
            var rnd = new Random();
            List<int> ports;
            if (s.Port >= 10000 && s.Port <= 10999)
            {
                int first = s.Port - (s.Port - 10000) % 100;
                int cur = s.Port;
                ports = Enumerable.Range(first, 100).Where(x => x != cur).OrderBy(x => rnd.Next()).Take(10).ToList();
            }
            else ports = new List<int> { s.Port };

            string h = s.HostIp, u = s.User, pw = s.Pass, old = currentIp;
            IpInfo found = null;
            int foundPort = 0, n = 0;
            foreach (var port in ports)
            {
                n++;
                ipSub.Text = "Пробую " + n + " из " + ports.Count + "…";
                int pp = port;
                var info = await Task.Run(() => Net.Check(h, pp, u, pw));
                if (info.SafeForPayment && info.Ip != old)
                {
                    found = info;
                    foundPort = pp;
                    break;
                }
            }
            if (found == null)
            {
                SetBusy(false, null);
                ShowIpText("Не нашёл подходящий IP", "Попробуй ещё раз", Theme.Warn);
                return;
            }
            lastNewIpOk = true;
            s.Port = foundPort;
            s.Save();
            NetMon.Note("сменил IP: порт " + foundPort + ", " + found.City + " " + found.Isp);
            ShowProxy();
            if (Bridge.Running)
            {
                ipSub.Text = "Переключаю…";
                await SwapOrRestart(false);
            }
            SetBusy(false, null);
            ShowIp(found, foundPort);
            warnKey = null;
            RefreshState();
        }

        async void PasteProxy()
        {
            string clip = "";
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText().Trim(); } catch { }
            string host, user, pass;
            int port;
            string prefill = Net.TryParseProxy(clip, out host, out port, out user, out pass) ? clip : "";
            string text = InputDialog.Ask(this, "Новый прокси",
                "Вставь строку из proxys.io («Листы» → login:password@ip:port).\nПодойдёт и формат адрес:порт:логин:пароль.", prefill, k);
            if (text == null) return;
            if (!Net.TryParseProxy(text, out host, out port, out user, out pass))
            {
                Msg("Не понял строку. Нужен формат логин:пароль@адрес:порт");
                return;
            }
            string previousTitle = ipMain.Text, previousDetail = ipSub.Text;
            Color previousColor = ipMain.ForeColor;
            SetBusy(true, "Проверяю новый прокси…");
            string h = host, u = user, pw = pass;
            int p = port;
            string ip = await Task.Run(() => Net.ResolveIPv4(h));
            if (ip == null)
            {
                SetBusy(false, null);
                ShowIpText(previousTitle, previousDetail, previousColor);
                Msg("Не удалось определить IP шлюза " + host + ". Проверь адрес прокси.");
                return;
            }
            var info = await Task.Run(() => Net.CheckPastedProxy(ip, p, u, pw));
            SetBusy(false, null);
            if (!info.Ok)
            {
                string detail = info.GatewayAccepted
                    ? (u.Length > 0 ? "Шлюз SOCKS5 принял логин и пароль." : "Шлюз SOCKS5 принял подключение без пароля.") + "\n" + info.Error
                    : "При прямой проверке шлюза: " + info.Error + ".";
                if (MessageBox.Show(this, detail + "\n\nСохранить введённые настройки?", "Новый прокси",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    ShowIpText(previousTitle, previousDetail, previousColor);
                    return;
                }
            }
            s.Host = host;
            s.HostIp = ip;
            s.Port = port;
            s.User = user;
            s.Pass = pass;
            s.Save();
            NetMon.Note("новый прокси: " + host + ":" + port);
            ShowProxy();
            if (Bridge.Running)
            {
                SetBusy(true, "Переключаю…");
                await SwapOrRestart(false);
                SetBusy(false, null);
            }
            ShowIp(info, port);
            warnKey = null;
            RefreshState();
        }

        static bool SystemProxyOn()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
            {
                if (key == null) return false;
                var v = key.GetValue("ProxyEnable");
                return v is int && (int)v == 1;
            }
        }

        void DisableSystemProxy()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings", true))
                if (key != null) key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
            InternetSetOption(IntPtr.Zero, 39, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, 37, IntPtr.Zero, 0);
        }

        // Tools like NekoRay set a Windows system proxy; if that tool is gone the port is dead and the internet drops.
        // On startup, if the system proxy points at a local port nothing is listening on, clear it so the net comes back.
        void ClearDeadSystemProxy()
        {
            try
            {
                if (!SystemProxyOn()) return;
                string server;
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                    server = key == null ? null : key.GetValue("ProxyServer") as string;
                if (string.IsNullOrEmpty(server)) return;
                var m = Regex.Match(server, @"127\.0\.0\.1:(\d+)");
                if (!m.Success) return;   // only touch local proxies, never a real corporate one
                int port = int.Parse(m.Groups[1].Value);
                bool alive = false;
                try { using (var t = new TcpClient()) { var ar = t.BeginConnect("127.0.0.1", port, null, null); alive = ar.AsyncWaitHandle.WaitOne(600) && t.Connected; } }
                catch { alive = false; }
                if (!alive)
                {
                    DisableSystemProxy();
                    NetMon.Note("убрал мёртвый системный прокси 127.0.0.1:" + port + " (интернет восстановлен)");
                }
            }
            catch { }
        }

        void PauseGearUp()
        {
            GearUp.Close();
            s.GearUpPaused = true;
            s.Save();
        }

        // Set when the proxy's exit IP changes: Epic keeps the old session until it is restarted.

        // Started through explorer.exe so Epic does not inherit our administrator rights.
        async void RestartEpic()
        {
            if (MessageBox.Show(this, "Эпик закроется и откроется заново.\nЕсли игра запущена, лучше сначала выйти из неё.", "Перезапуск Эпика",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            string path = null;
            foreach (var p in Process.GetProcessesByName("EpicGamesLauncher"))
            {
                try { if (path == null) path = p.MainModule.FileName; } catch { }
                p.Dispose();
            }
            await Task.Run(() => { Procs.Kill("EpicGamesLauncher", "EpicWebHelper"); Thread.Sleep(1500); });
            if (path != null && File.Exists(path)) Process.Start("explorer.exe", "\"" + path + "\"");
            else Process.Start("explorer.exe", "com.epicgames.launcher://store");
            warnKey = null;
            RefreshState();
        }

        // Owner only: turns a friend's PC code into a key for that PC.
        void IssueKey()
        {
            string input = InputDialog.Ask(this, "Выдать ключ", "Вставь код компьютера, который прислал друг (вида ABCD-1234-EF56).", "", k);
            if (input == null) return;
            string code = License.NormalizeCode(input);
            if (code == null)
            {
                Msg("Это не похоже на код компьютера: нужно 12 символов, например ABCD-1234-EF56.");
                return;
            }
            string key = License.Issue(code);
            try { File.AppendAllText(Path.Combine(Settings.Dir, "src", "issued-keys.txt"), DateTime.Now.ToString("dd.MM.yyyy HH:mm") + "  " + code + Environment.NewLine); } catch { }
            try { Clipboard.SetText(key); } catch { }
            Msg("Ключ для " + code + " скопирован. Отправь его другу — он вставит его в окно активации.");
        }

        // Quiet check on start: only changes the link text when a newer version is out.
        async void CheckUpdateQuietly()
        {
            Updater.Release r = null;
            try { r = await Task.Run(() => Updater.Latest()); } catch { }
            if (!Updater.IsNewer(r)) return;
            pendingUpdate = r;
            updLink.Text = "Есть обновление!";
            updLink.LinkColor = Theme.Accent2;
        }

        async void UpdateClicked()
        {
            if (updBusy) return;
            updBusy = true;
            string was = updLink.Text;
            updLink.Text = "Проверяю…";
            try
            {
                var r = await Task.Run(() => Updater.Latest());
                if (!Updater.IsNewer(r))
                {
                    updLink.Text = was;
                    Msg(r == null ? "Обновлений пока не выкладывали. У тебя версия " + Updater.Version + "."
                                  : "У тебя последняя версия (" + Updater.Version + ").");
                    return;
                }
                string notes = r.Notes.Trim();
                if (notes.Length > 600) notes = notes.Substring(0, 600) + "…";
                if (MessageBox.Show(this, "Вышла версия " + r.Tag.TrimStart('v', 'V') + " (у тебя " + Updater.Version + ")." +
                        (notes.Length > 0 ? "\n\nЧто нового:\n" + notes : "") +
                        "\n\nОбновить сейчас? Программа перезапустится, прокси и настройки останутся как есть.",
                        "Обновление", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
                {
                    updLink.Text = was;
                    return;
                }
                updLink.Text = "Скачиваю…";
                await Task.Run(() => Updater.Install(r));
                NetMon.Note("обновление до " + r.Tag);
                Updater.Relaunch();
                Close();
            }
            catch (Exception e)
            {
                updLink.Text = was;
                Msg("Не получилось обновиться: " + e.Message);
            }
            finally { updBusy = false; }
        }

        // HoYoverse's "too many attempts" sticks to the device id the game keeps in the registry; without it the game makes a new one.
        void ResetGenshinDevice()
        {
            const string keyPath = @"Software\miHoYoSDK", name = "MIHOYOSDK_DEVICE_ID";
            string running = Process.GetProcessesByName("GenshinImpact").Length > 0
                ? "Геншин сейчас открыт — полностью закрой его и запусти заново."
                : "Теперь запусти Геншин.";
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(keyPath, true))
                {
                    object old = key == null ? null : key.GetValue(name);
                    if (old == null)
                    {
                        Msg("ID устройства Геншина уже удалён.\n" + running);
                        return;
                    }
                    File.AppendAllText(Path.Combine(Settings.Dir, "genshin-device-backup.txt"),
                        DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + "  " + name + "=" + old + Environment.NewLine);
                    key.DeleteValue(name, false);
                }
                NetMon.Note("сброшен ID устройства Геншина");
                Msg("Готово: ID устройства Геншина удалён.\n" + running);
            }
            catch (Exception e)
            {
                Msg("Не получилось удалить: " + e.Message);
            }
        }

        // The Epic build of Genshin gets its Epic login once, at launch, through launcher_epic.exe.
        // After a core restart or an IP change that login goes stale and the shop shows no products;
        // a full restart of Epic and the game (what fixed it by hand in Task Manager) gets a fresh one.
        const string GenshinEpicUri = "com.epicgames.launcher://apps/879b0d8776ab46a59a129983ba78f0ce%3A7d690c122fde4c60bed85405f343ad10%3A41869934302e4b8cafac2d3c0e7c293d?action=launch&silent=true";

        static readonly string[] GameProcs =
            { "GenshinImpact", "launcher_epic", "HYP", "HYPHelper", "HYPWorker", "HYUpdater", "HYSafeMode", "crashreport" };

        // Install folder from Epic's own manifest, so it works wherever the game lives.
        public static string GenshinDir()
        {
            try
            {
                foreach (var f in Directory.GetFiles(@"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests", "*.item"))
                {
                    var m = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(f)) as Dictionary<string, object>;
                    if (m != null && m.ContainsKey("CatalogItemId") && (m["CatalogItemId"] as string) == "7d690c122fde4c60bed85405f343ad10")
                        return m["InstallLocation"] as string;
                }
            }
            catch { }
            return null;
        }

        // Returns how many processes were still alive and got killed.
        static int KillGameFolder()
        {
            string dir = GenshinDir();
            int killed = 0;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    bool mine = GameProcs.Any(n => string.Equals(p.ProcessName, n, StringComparison.OrdinalIgnoreCase));
                    if (!mine && dir != null)
                    {
                        string path = null;
                        try { path = p.MainModule.FileName; } catch { }
                        mine = path != null && path.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
                    }
                    if (mine) { p.Kill(); p.WaitForExit(5000); killed++; }
                }
                catch { }
                finally { p.Dispose(); }
            }
            return killed;
        }

        void RestartEpicAndGenshin() { var t = RestartGameAsync(true); }

        async Task RestartGameAsync(bool ask)
        {
            if (ask && MessageBox.Show(this, "Геншин и Эпик закроются, потом Эпик откроется и сам запустит Геншин.\nЕсли ты в бою или в диалоге — сначала дойди до безопасного места.",
                    "Перезапуск Эпика и Геншина", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            btnGameRestart.Enabled = false;
            btnGameRestart.Text = "Закрываю…";
            await Task.Run(() =>
            {
                // Everything started from the game folder (HYP.exe and helpers included), or Epic keeps saying the game is running.
                for (int round = 0; round < 3 && KillGameFolder() > 0; round++) Thread.Sleep(1000);
                Procs.Kill("EpicGamesLauncher", "EpicWebHelper", "EOSOverlayRenderer-Win64-Shipping");
                Thread.Sleep(2500);
            });
            NetMon.Note("перезапуск Эпика и Геншина");
            // explorer.exe opens the link without our administrator rights, the same way a desktop shortcut does.
            // A cold-starting Epic drops the launch request, so it is repeated until the game shows up.
            btnGameRestart.Text = "Запускаю Геншин…";
            bool started = false;
            for (int i = 0; i < 6 && !started; i++)
            {
                Process.Start("explorer.exe", "\"" + GenshinEpicUri + "\"");
                for (int w = 0; w < 10 && !started; w++)
                {
                    await Task.Delay(1000);
                    started = Procs.Any("launcher_epic") || Procs.Any("GenshinImpact");
                }
            }
            if (!started) Msg("Эпик открылся, но Геншин не запустился сам. Запусти его в Эпике вручную.");
            btnGameRestart.Text = "Перезапустить Эпик и Геншин (не грузятся товары)";
            btnGameRestart.Enabled = true;
            warnKey = null;
            RefreshState();
        }

        // A server named "RU …" or mentioning Russia exits inside Russia, so Epic through it sees a Russian IP.
        static bool IsRussianServer(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.TrimStart();
            return n.StartsWith("RU ", StringComparison.OrdinalIgnoreCase) || n.IndexOf("Росси", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Reads "X из Y ГБ · до DD.MM.YYYY" from the subscription line and warns when VPN is about to run out.
        List<Warning> SubWarnings()
        {
            var list = new List<Warning>();
            if (s.SubUrl.Length == 0 || s.SubInfo.Length == 0) return list;
            var gb = Regex.Match(s.SubInfo, @"([\d.,]+)\s*из\s*([\d.,]+)\s*ГБ");
            if (gb.Success)
            {
                double used, total;
                if (double.TryParse(gb.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out used) &&
                    double.TryParse(gb.Groups[2].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out total))
                {
                    double left = total - used;
                    if (left <= 3)
                        list.Add(new Warning { Key = "subgb", Text = "На VPN осталось " + left.ToString("0.#", new CultureInfo("ru-RU")) + " ГБ — пора пополнить подписку", Color = Theme.Warn });
                }
            }
            var dt = Regex.Match(s.SubInfo, @"до\s+(\d{2})\.(\d{2})\.(\d{4})");
            if (dt.Success)
            {
                try
                {
                    var exp = new DateTime(int.Parse(dt.Groups[3].Value), int.Parse(dt.Groups[2].Value), int.Parse(dt.Groups[1].Value));
                    int days = (int)(exp.Date - DateTime.Now.Date).TotalDays;
                    if (days < 0) list.Add(new Warning { Key = "subexp", Text = "Подписка VPN кончилась " + exp.ToString("dd.MM") + " — продли", Color = Theme.Bad });
                    else if (days <= 3) list.Add(new Warning { Key = "subexp", Text = "Подписка VPN кончается " + exp.ToString("dd.MM") + " — продли", Color = Theme.Warn });
                }
                catch { }
            }
            return list;
        }

        void OpenHistory()
        {
            Process.Start("notepad.exe", "\"" + History.Render() + "\"");
        }

        // Clears what Epic's embedded browser and Chrome keep: webcache, cookies, DNS. Not a network reset.
        async void ClearCache()
        {
            if (MessageBox.Show(this, "Закрою Эпик и Chrome и почищу их кэш: страницу оплаты Эпика, логи, DNS и кэш Chrome.\nНа других сайтах останешься залогинен. Логины не слетят.",
                    "Очистить кэш", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            btnClearCache.Enabled = false;
            btnClearCache.Text = "Чищу...";
            string report = await Task.Run(() => DoClearCache());
            btnClearCache.Text = "Очистить кэш Эпика и браузера";
            btnClearCache.Enabled = true;
            Msg(report);
        }

        static string DoClearCache()
        {
            var done = new List<string>();
            try { Procs.Kill("EpicGamesLauncher", "EpicWebHelper", "launcher_epic", "chrome"); Thread.Sleep(2500); } catch { }
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            try
            {
                string saved = Path.Combine(la, "EpicGamesLauncher", "Saved");
                if (Directory.Exists(saved))
                    foreach (var dir in Directory.GetDirectories(saved))
                    {
                        string n = Path.GetFileName(dir);
                        if (n.IndexOf("webcache", StringComparison.OrdinalIgnoreCase) >= 0 || n == "Logs" || n == "Intermediate")
                            try { Directory.Delete(dir, true); done.Add("Эпик: " + n); } catch { }
                    }
            }
            catch { }
            try
            {
                string def = Path.Combine(la, "Google", "Chrome", "User Data", "Default");
                foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", Path.Combine("Service Worker", "CacheStorage") })
                {
                    string d = Path.Combine(def, sub);
                    if (Directory.Exists(d)) try { Directory.Delete(d, true); done.Add("Chrome: " + sub); } catch { }
                }
            }
            catch { }
            try { var psi = new ProcessStartInfo("ipconfig", "/flushdns") { UseShellExecute = false, CreateNoWindow = true }; using (var pr = Process.Start(psi)) pr.WaitForExit(5000); done.Add("DNS Windows"); } catch { }
            NetMon.Note("очищен кэш Эпика и браузера");
            return done.Count == 0 ? "Чистить было нечего." : "Готово. Очищено:\n* " + string.Join("\n* ", done.ToArray());
        }

        // Full Windows network reset: winsock + TCP/IP + DNS, then a reboot (the user presses this on purpose).
        async void NetReset()
        {
            if (MessageBox.Show(this, "Сброшу сетевые настройки Windows (winsock, TCP/IP, DNS) и перезагружу компьютер через минуту.\n\nПосле перезагрузки: заново подключись к Wi-Fi; VPN-адаптеры (Tailscale, Radmin и т.п.) могут слететь — откроешь их, они переставятся.\n\nСохрани всё важное. Продолжить?",
                    "Сброс сети Windows", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            btnNetReset.Enabled = false;
            btnNetReset.Text = "Сбрасываю...";
            await Task.Run(() =>
            {
                Bridge.Stop();
                Core.Stop();
                foreach (var args in new[] { "winsock reset", "int ip reset", "int ipv4 reset", "int tcp reset" })
                    Run("netsh", args);
                Run("ipconfig", "/flushdns");
            });
            s.EpicOn = false;
            s.Save();
            NetMon.Note("сброс сети Windows + перезагрузка");
            Run("shutdown", "/r /t 60 /c \"Сброс сети: компьютер перезагрузится через минуту\"");
            Msg("Сеть сброшена. Компьютер перезагрузится через минуту.\nЕсли передумал — открой cmd и набери: shutdown /a");
        }

        static void Run(string exe, string args)
        {
            try { var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }; using (var pr = Process.Start(psi)) pr.WaitForExit(15000); } catch { }
        }

        // Closing the window keeps the app lanes (VS Code, Discord...) running on purpose; this stops everything and exits.
        async void FullOff()
        {
            if (MessageBox.Show(this, "Выключу всё: прокси для Эпика и все VPN-линии (VS Code, Discord, Telegram, YouTube, Chrome), и закрою программу.\nVPN для VS Code и ChatGPT тоже отключится.",
                    "Выключить полностью", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
            shuttingDown = true;
            btnFullOff.Enabled = false;
            btnFullOff.Text = "Выключаю…";
            await networkGate.WaitAsync();
            try { await Task.Run(() => { Bridge.Stop(); Core.Stop(); }); }
            finally { networkGate.Release(); }
            s.EpicOn = false;
            s.Save();
            NetMon.Note("программа выключена полностью");
            Close();
        }

        void OpenNetLog()
        {
            if (File.Exists(NetMon.LogPath)) Process.Start("notepad.exe", "\"" + NetMon.LogPath + "\"");
            else Msg("Журнал интернета появится через несколько секунд после запуска приложения.");
        }

        void OpenLog()
        {
            if (File.Exists(Bridge.LogPath)) Process.Start("notepad.exe", "\"" + Bridge.LogPath + "\"");
            else Msg("Журнала пока нет, он появится после включения.");
        }

        void Notify(string text)
        {
            if (shuttingDown || IsDisposed) return;
            vpnStatus.Text = text;
            vpnStatus.ForeColor = Theme.Muted;
        }

        void Msg(string text)
        {
            MessageBox.Show(this, text, "VPN Proxy", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

#if PREVIEW
    static class Preview
    {
        public static void Run(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            var f = new MainForm();
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-5000, -5000);
            f.ShowInTaskbar = false;
            f.Show();
            var until = DateTime.Now.AddSeconds(args.Length > 1 ? int.Parse(args[1]) : 6);
            while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(30); }
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(args[0], ImageFormat.Png);
            }
            f.Close();
        }
    }
#endif
}

