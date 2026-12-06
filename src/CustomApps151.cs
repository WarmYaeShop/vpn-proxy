using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace EpicUA
{
    class CustomAppRule
    {
        public string Path { get; set; }
        public string Mode { get; set; }
    }

    static class CustomApps
    {
        static readonly object FileGate = new object();
        public static string FilePath { get { return System.IO.Path.Combine(Settings.Dir, "custom-apps.json"); } }

        public static List<CustomAppRule> Snapshot(IEnumerable<CustomAppRule> rules)
        {
            if (rules == null) throw new ArgumentNullException("rules");
            return rules.Select(r => r == null ? null : new CustomAppRule { Path = r.Path, Mode = r.Mode }).ToList();
        }

        public static void Validate(IEnumerable<CustomAppRule> rules, bool requireExists)
        {
            if (rules == null) throw new InvalidDataException("Список приложений отсутствует.");
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rule in rules)
            {
                if (rule == null || String.IsNullOrWhiteSpace(rule.Path))
                    throw new InvalidDataException("У приложения отсутствует путь к EXE.");
                string path = rule.Path;
                if (path.IndexOfAny(new[] { ';', '*', '?', '"', '\r', '\n', '\0' }) >= 0 ||
                    !System.IO.Path.IsPathRooted(path) ||
                    !String.Equals(System.IO.Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(System.IO.Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
                    path.Substring(2).Contains(":"))
                    throw new InvalidDataException("Нужен полный путь к EXE без специальных символов: " + path);
                if (Encoding.UTF8.GetByteCount(path) > 254)
                    throw new InvalidDataException("Путь слишком длинный для ProxyBridge (максимум 254 байта UTF-8): " + path);
                string name = System.IO.Path.GetFileName(path);
                string[] excluded = { "vpnproxy-core.exe", "ProxyBridge_CLI.exe", "ProxyBridge.exe", "xray.exe", "sing-box.exe", "VPNProxy.exe" };
                if (excluded.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                    String.Equals(path, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Нельзя перенаправлять собственное приложение, VPN-ядро или ProxyBridge: " + name);
                if (rule.Mode != "vpn" && rule.Mode != "proxy" && rule.Mode != "direct")
                    throw new InvalidDataException("Неизвестный маршрут приложения: " + rule.Mode);
                if (!paths.Add(path)) throw new InvalidDataException("Приложение уже добавлено: " + path);
                if (requireExists && !File.Exists(path)) throw new FileNotFoundException("EXE-файл не найден.", path);
            }
        }

        public static List<CustomAppRule> Load()
        {
            lock (FileGate)
            {
                if (!File.Exists(FilePath)) return new List<CustomAppRule>();
                try
                {
                    var rules = new JavaScriptSerializer().Deserialize<List<CustomAppRule>>(File.ReadAllText(FilePath, Encoding.UTF8));
                    Validate(rules, false);
                    return Snapshot(rules);
                }
                catch (Exception ex)
                {
                    throw new InvalidDataException("Не удалось прочитать правила приложений из " + FilePath + ". " + ex.Message, ex);
                }
            }
        }

        public static void Save(IEnumerable<CustomAppRule> rules)
        {
            var snapshot = Snapshot(rules);
            Validate(snapshot, false);
            string json = new JavaScriptSerializer().Serialize(snapshot);
            lock (FileGate)
            {
                Directory.CreateDirectory(Settings.Dir);
                string temporary = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                    using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.Write(bytes, 0, bytes.Length);
                        stream.Flush(true);
                    }
                    if (File.Exists(FilePath)) File.Replace(temporary, FilePath, null);
                    else File.Move(temporary, FilePath);
                }
                finally
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }
            }
        }
    }

    sealed class CustomAppsEditor : Form
    {
        readonly List<CustomAppRule> rules;
        readonly ListView list;
        readonly ComboBox mode;
        readonly Button apply;
        readonly Func<List<CustomAppRule>, Task> applyAsync;
        bool applying;
        static readonly string[] Modes = { "vpn", "proxy", "direct" };

        public CustomAppsEditor(IEnumerable<CustomAppRule> initial, Func<List<CustomAppRule>, Task> onApply)
        {
            if (onApply == null) throw new ArgumentNullException("onApply");
            rules = CustomApps.Snapshot(initial);
            applyAsync = onApply;
            Text = "Свои приложения";
            ClientSize = new Size(850, 420);
            MinimumSize = new Size(660, 380);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F(10);
            ShowInTaskbar = false;
            var description = new Label { Text = "VPN и прокси работают с TCP, UDP блокируется. Применение списка переподключит сеть. Напрямую имеет приоритет над режимом всего ПК.", Dock = DockStyle.Top, Height = 48, Padding = new Padding(12, 12, 8, 0) };
            list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BackColor = Theme.Card, ForeColor = Theme.Text };
            list.Columns.Add("Приложение (полный путь)", 550);
            list.Columns.Add("Маршрут", 160);
            list.Columns.Add("Файл", 100);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(8), WrapContents = false };
            mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 175 };
            mode.Items.AddRange(new object[] { "VPN — выбранный сервер", "Прокси — настроенный", "Напрямую" });
            mode.SelectedIndex = 0;
            var add = MakeButton("Добавить EXE", 120);
            var remove = MakeButton("Удалить", 90);
            apply = MakeButton("Применить", 110);
            var cancel = MakeButton("Отмена", 85);
            actions.Controls.AddRange(new Control[] { add, remove, mode, apply, cancel });
            Controls.Add(list);
            Controls.Add(actions);
            Controls.Add(description);
            add.Click += Add;
            remove.Click += delegate
            {
                if (list.SelectedIndices.Count == 0) return;
                rules.RemoveAt(list.SelectedIndices[0]);
                RefreshRows(-1);
            };
            mode.SelectedIndexChanged += delegate
            {
                if (list.SelectedIndices.Count == 0) return;
                int index = list.SelectedIndices[0];
                rules[index].Mode = Modes[mode.SelectedIndex];
                list.Items[index].SubItems[1].Text = ModeLabel(rules[index].Mode);
            };
            list.SelectedIndexChanged += delegate
            {
                if (list.SelectedIndices.Count > 0)
                    mode.SelectedIndex = Array.IndexOf(Modes, rules[list.SelectedIndices[0]].Mode);
            };
            apply.Click += Apply;
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (applying) e.Cancel = true; };
            Shown += delegate { Theme.DarkTitle(Handle); };
            RefreshRows(-1);
        }

        static Button MakeButton(string text, int width)
        {
            return new Button { Text = text, Width = width, Height = 30, FlatStyle = FlatStyle.Flat, BackColor = Theme.Card, ForeColor = Theme.Text };
        }

        static string ModeLabel(string value)
        {
            if (value == "vpn") return "VPN";
            if (value == "proxy") return "Украинский прокси";
            return "Напрямую";
        }

        void RefreshRows(int selected)
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var rule in rules)
                list.Items.Add(new ListViewItem(new[] { rule.Path, ModeLabel(rule.Mode), File.Exists(rule.Path) ? "Найден" : "Не найден" }));
            if (selected >= 0) list.Items[selected].Selected = true;
            list.EndUpdate();
        }

        void Add(object sender, EventArgs e)
        {
            using (var picker = new OpenFileDialog { Title = "Выбери приложение", Filter = "Приложения (*.exe)|*.exe", CheckFileExists = true, Multiselect = false })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var rule = new CustomAppRule { Path = System.IO.Path.GetFullPath(picker.FileName), Mode = Modes[mode.SelectedIndex] };
                    CustomApps.Validate(new[] { rule }, true);
                    var candidate = CustomApps.Snapshot(rules);
                    candidate.Add(rule);
                    CustomApps.Validate(candidate, false);
                    rules.Add(rule);
                    RefreshRows(rules.Count - 1);
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        async void Apply(object sender, EventArgs e)
        {
            applying = true;
            Enabled = false;
            apply.Text = "Применяю…";
            try
            {
                var snapshot = CustomApps.Snapshot(rules);
                CustomApps.Validate(snapshot, false);
                await applyAsync(snapshot);
                applying = false;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally
            {
                applying = false;
                if (!IsDisposed) { Enabled = true; apply.Text = "Применить"; }
            }
        }
    }
}
