using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DesktopGameRemap
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args.Length == 2 && args[0] == "--diagnose")
            {
                Environment.ExitCode = Diagnose(args[1]);
                return;
            }

            bool created;
            using (var instance = new Mutex(true, @"Local\DesktopGameRemap.81dd8bd2", out created))
            {
                if (!created)
                {
                    Environment.ExitCode = 2;
                    return;
                }
                try
                {
                    using (var context = new TrayContext(Array.IndexOf(args, "--paused") >= 0))
                        Application.Run(context);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message, "桌面改键", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Environment.ExitCode = 1;
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        internal static Icon LoadIcon(Size size)
        {
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream("DesktopGameRemap.Icon"))
                return new Icon(stream, size);
        }

        private static int Diagnose(string output)
        {
            try
            {
                using (var trayImage = LoadIcon(SystemInformation.SmallIconSize))
                using (var policy = new ForegroundPolicy())
                using (var hooks = new InputHooks(policy))
                {
                    string warning;
                    var settings = Settings.Load(out warning);
                    policy.UpdateExclusions(settings.Exclusions, settings.DisabledAutoDirectories);
                    hooks.Paused = true;
                    hooks.Start();
                    using (var timer = new System.Windows.Forms.Timer { Interval = 1200 })
                    {
                        timer.Tick += delegate { Application.ExitThread(); };
                        timer.Start();
                        Application.Run();
                    }
                    File.WriteAllText(output, hooks.Status + Environment.NewLine + policy.Report, Encoding.UTF8);
                }
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(output, ex.ToString(), Encoding.UTF8);
                return 1;
            }
        }
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private readonly Settings settings;
        private readonly ForegroundPolicy policy;
        private readonly InputHooks hooks;
        private readonly NotifyIcon icon;
        private readonly Icon trayImage;
        private readonly ContextMenuStrip menu;
        private readonly ToolStripMenuItem pause, startup, side1, side2;
        private readonly string loadWarning;

        public TrayContext(bool startPaused)
        {
            settings = Settings.Load(out loadWarning);
            policy = new ForegroundPolicy();
            policy.UpdateExclusions(settings.Exclusions, settings.DisabledAutoDirectories);
            hooks = new InputHooks(policy) { Paused = startPaused || loadWarning != null, SideButton = settings.SideButton };
            try { hooks.Start(); }
            catch
            {
                hooks.Dispose();
                policy.Dispose();
                throw;
            }

            menu = new ContextMenuStrip();
            pause = Add("暂停改键", delegate { hooks.Paused = !hooks.Paused; UpdateTooltip(); });
            startup = Add("随 Windows 登录启动", ToggleStartup);
            menu.Items.Add(new ToolStripSeparator());
            Add("游戏排除清单与状态…", ShowGames);
            Add("立即刷新游戏库", delegate { policy.Refresh(); });
            var side = new ToolStripMenuItem("选择要映射的鼠标侧键");
            side1 = new ToolStripMenuItem("XButton1（通常为侧键 4）", null, delegate { ChangeSide(1); });
            side2 = new ToolStripMenuItem("XButton2（通常为侧键 5）", null, delegate { ChangeSide(2); });
            side.DropDownItems.AddRange(new ToolStripItem[] { side1, side2 });
            menu.Items.Add(side);
            menu.Items.Add(new ToolStripSeparator());
            Add("退出", ExitThread);
            menu.Opening += delegate { UpdateMenu(); };

            trayImage = Program.LoadIcon(SystemInformation.SmallIconSize);
            icon = new NotifyIcon { Icon = trayImage, ContextMenuStrip = menu, Visible = true };
            icon.DoubleClick += delegate { ShowGames(); };
            UpdateTooltip();
            if (loadWarning != null)
                icon.ShowBalloonTip(6000, "桌面改键", loadWarning, ToolTipIcon.Warning);
        }

        private ToolStripMenuItem Add(string title, Action action)
        {
            var item = new ToolStripMenuItem(title, null, delegate { action(); });
            menu.Items.Add(item);
            return item;
        }

        private void UpdateTooltip() { icon.Text = hooks.Paused ? "桌面改键（已暂停）" : "桌面改键"; }

        private void UpdateMenu()
        {
            pause.Checked = hooks.Paused;
            side1.Checked = settings.SideButton == 1;
            side2.Checked = settings.SideButton == 2;
            try
            {
                startup.Enabled = true;
                startup.Checked = Startup.PointsHere() && !Startup.DisabledByWindows();
            }
            catch { startup.Enabled = false; }
        }

        private void ToggleStartup()
        {
            try
            {
                if (Startup.PointsHere() && Startup.DisabledByWindows())
                {
                    MessageBox.Show("Windows 已禁用该启动项。请在设置 → 应用 → 启动中重新打开。", "桌面改键");
                    return;
                }
                Startup.Set(!Startup.PointsHere());
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void ChangeSide(int side)
        {
            int old = settings.SideButton;
            try
            {
                settings.SideButton = side;
                settings.Save();
                hooks.SideButton = side;
            }
            catch (Exception ex) { settings.SideButton = old; ShowError(ex); }
        }

        private void ShowGames()
        {
            using (var windowImage = Program.LoadIcon(SystemInformation.IconSize))
            using (var form = new GameSettingsForm(settings, policy, hooks, loadWarning) { Icon = windowImage })
                form.ShowDialog();
        }

        internal static void ShowError(Exception ex)
        {
            MessageBox.Show(ex.Message, "桌面改键", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        protected override void ExitThreadCore()
        {
            icon.Visible = false;
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                hooks.Dispose();
                policy.Dispose();
                icon.Dispose();
                trayImage.Dispose();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class GameSettingsForm : Form
    {
        private readonly Settings settings;
        private readonly ForegroundPolicy policy;
        private readonly InputHooks hooks;
        private readonly string warning;
        private readonly ListBox automatic = NewList();
        private readonly ListBox exclusions = NewList();
        private readonly TextBox automaticPath = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        private readonly TextBox report = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 78 };
        private readonly Label automaticHint = new Label { AutoSize = true };
        private readonly Label manualHint = new Label { AutoSize = true };
        private readonly Button allow, restore, remove;
        private readonly Action saveSettings;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };

        public GameSettingsForm(Settings settings, ForegroundPolicy policy, InputHooks hooks, string warning, Action saveSettings = null)
        {
            this.settings = settings;
            this.policy = policy;
            this.hooks = hooks;
            this.warning = warning;
            this.saveSettings = saveSettings ?? settings.Save;
            Text = "桌面改键 — 游戏排除清单";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(720, 510);
            MinimumSize = new Size(580, 420);

            var layout = NewLayout(4, 10);
            layout.RowStyles[2] = new RowStyle(SizeType.Absolute, 72);
            layout.Controls.Add(new Label { Text = "选中一项即可调整。已排除 = 在该应用中保留原键。", AutoSize = true }, 0, 0);
            var tabs = new TabControl { Dock = DockStyle.Fill };
            layout.Controls.Add(tabs, 0, 1);
            layout.Controls.Add(report, 0, 2);
            layout.Controls.Add(Buttons(Button("刷新游戏库", delegate { policy.Refresh(); })), 0, 3);
            Controls.Add(layout);

            var autoTab = new TabPage("自动识别");
            automatic.AccessibleName = "自动识别的游戏";
            automaticPath.AccessibleName = "选中目录的完整路径";
            var autoLayout = NewLayout(4, 1);
            allow = Button("对选中项启用改键", delegate { SetAutomaticExclusion(false); });
            restore = Button("恢复自动排除", delegate { SetAutomaticExclusion(true); });
            autoLayout.Controls.Add(automaticHint, 0, 0);
            autoLayout.Controls.Add(automatic, 0, 1);
            autoLayout.Controls.Add(automaticPath, 0, 2);
            autoLayout.Controls.Add(Buttons(allow, restore), 0, 3);
            autoTab.Controls.Add(autoLayout);
            tabs.TabPages.Add(autoTab);

            var manualTab = new TabPage("手动排除");
            exclusions.AccessibleName = "手动排除规则";
            var manualLayout = NewLayout(3, 1);
            remove = Button("移除选中规则", RemoveSelected);
            manualLayout.Controls.Add(manualHint, 0, 0);
            manualLayout.Controls.Add(exclusions, 0, 1);
            manualLayout.Controls.Add(Buttons(Button("添加 EXE…", AddExecutable), Button("添加目录…", AddDirectory), remove), 0, 2);
            manualTab.Controls.Add(manualLayout);
            tabs.TabPages.Add(manualTab);

            automatic.SelectedIndexChanged += delegate { UpdateButtons(); };
            exclusions.SelectedIndexChanged += delegate { UpdateButtons(); };
            ReloadManual();
            UpdateView();
            timer.Tick += delegate { UpdateView(); };
            timer.Start();
        }

        private static Button Button(string text, Action click)
        {
            var button = new Button { Text = text, AutoSize = true };
            button.Click += delegate { click(); };
            return button;
        }

        private static ListBox NewList()
        {
            return new ListBox { Dock = DockStyle.Fill, HorizontalScrollbar = true, IntegralHeight = false };
        }

        private static TableLayoutPanel NewLayout(int rows, int padding)
        {
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(padding), ColumnCount = 1, RowCount = rows };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < rows; i++)
                layout.RowStyles.Add(i == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            return layout;
        }

        private static FlowLayoutPanel Buttons(params Button[] buttons)
        {
            var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
            row.Controls.AddRange(buttons);
            return row;
        }

        private void UpdateView()
        {
            var snapshot = policy.GetGameSettingsSnapshot();
            var comparer = StringComparer.OrdinalIgnoreCase;
            var detected = new System.Collections.Generic.HashSet<string>(snapshot.DetectedDirectories, comparer);
            var disabled = new System.Collections.Generic.HashSet<string>(snapshot.DisabledAutoDirectories, comparer);
            var paths = new System.Collections.Generic.SortedSet<string>(detected, comparer);
            paths.UnionWith(disabled);
            var rows = new System.Collections.Generic.List<RuleRow>();
            foreach (string path in paths)
            {
                bool isDetected = detected.Contains(path);
                bool isDisabled = disabled.Contains(path);
                string name = Path.GetFileName(path);
                if (String.IsNullOrEmpty(name)) name = path;
                string state = isDisabled ? "已放行" : "已排除";
                if (!isDetected) state += " · 当前未检测到";
                rows.Add(new RuleRow(path, false, isDisabled, state + "  |  " + name));
            }
            ReplaceRows(automatic, rows.ToArray());
            automaticHint.Text = detected.Count == 0 ? "尚未发现游戏；可刷新游戏库或使用手动排除。"
                : "检测到 " + detected.Count + " 项。放行只取消这条自动规则，不影响手动排除。";
            string text = hooks.Status + Environment.NewLine + snapshot.Status;
            if (warning != null) text = warning + Environment.NewLine + text;
            if (!String.Equals(report.Text, text, StringComparison.Ordinal)) report.Text = text;
            UpdateButtons();
        }

        private void ReloadManual()
        {
            var rows = new System.Collections.Generic.List<RuleRow>();
            foreach (var entry in PolicyPaths.Exclusions(settings.Exclusions))
            {
                var row = new RuleRow(entry.Path, entry.FileOnly, false,
                    (entry.FileOnly ? "程序  |  " : "目录  |  ") + entry.Path);
                if (!rows.Exists(existing => existing.SameKey(row))) rows.Add(row);
            }
            ReplaceRows(exclusions, rows.ToArray());
            manualHint.Text = rows.Count == 0 ? "尚未添加手动排除规则。"
                : "选中一条手动规则即可移除；不会删除文件。";
        }

        private static void ReplaceRows(ListBox list, RuleRow[] rows)
        {
            if (list.Items.Count == rows.Length)
            {
                bool unchanged = true;
                for (int i = 0; i < rows.Length && unchanged; i++)
                {
                    var old = (RuleRow)list.Items[i];
                    unchanged = old.SameKey(rows[i]) && String.Equals(old.Label, rows[i].Label, StringComparison.Ordinal);
                }
                if (unchanged) return;
            }
            var selection = list.SelectedItem as RuleRow;
            int previousTop = list.TopIndex;
            var top = previousTop >= 0 && previousTop < list.Items.Count ? list.Items[previousTop] as RuleRow : null;
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                list.Items.AddRange(rows);
                list.SelectedIndex = Array.FindIndex(rows, row => row.SameKey(selection));
                int topIndex = Array.FindIndex(rows, row => row.SameKey(top));
                if (topIndex >= 0) list.TopIndex = topIndex;
            }
            finally { list.EndUpdate(); }
        }

        private void UpdateButtons()
        {
            var selected = automatic.SelectedItem as RuleRow;
            allow.Enabled = selected != null && !selected.Disabled;
            restore.Enabled = selected != null && selected.Disabled;
            remove.Enabled = exclusions.SelectedItem != null;
            string path = selected == null ? String.Empty : selected.Path;
            if (automaticPath.Text != path) automaticPath.Text = path;
        }

        private void SetAutomaticExclusion(bool enabled)
        {
            var selected = automatic.SelectedItem as RuleRow;
            if (selected == null || selected.Disabled != enabled) return;
            var updated = new System.Collections.Generic.HashSet<string>(settings.DisabledAutoDirectories, StringComparer.OrdinalIgnoreCase);
            if (enabled) updated.Remove(selected.Path);
            else updated.Add(selected.Path);
            var directories = new string[updated.Count];
            updated.CopyTo(directories);
            Apply(settings.Exclusions, directories);
        }

        private sealed class RuleRow
        {
            internal readonly string Path, Label;
            internal readonly bool FileOnly, Disabled;

            internal RuleRow(string path, bool fileOnly, bool disabled, string label)
            {
                Path = path;
                FileOnly = fileOnly;
                Disabled = disabled;
                Label = label;
            }

            internal bool SameKey(RuleRow other)
            {
                return other != null && FileOnly == other.FileOnly && String.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);
            }

            public override string ToString() { return Label; }
        }

        private void AddExecutable()
        {
            using (var picker = new OpenFileDialog { Filter = "可执行文件 (*.exe)|*.exe", CheckFileExists = true })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                if (!picker.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, "请选择一个 .exe 文件。", Text);
                    return;
                }
                AddPath(picker.FileName);
            }
        }

        private void AddDirectory()
        {
            using (var picker = new FolderBrowserDialog { ShowNewFolderButton = false })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                string selected = picker.SelectedPath;
                if (selected.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) selected += Path.DirectorySeparatorChar;
                AddPath(selected);
            }
        }

        private void AddPath(string path)
        {
            var entries = PolicyPaths.Exclusions(new[] { path });
            if (entries.Length == 0) return;
            var entry = entries[0];
            var row = new RuleRow(entry.Path, entry.FileOnly, false, String.Empty);
            var updated = new System.Collections.Generic.List<string>(settings.Exclusions);
            if (updated.Exists(value => MatchesManualRule(value, row))) return;
            updated.Add(path);
            Apply(updated.ToArray(), settings.DisabledAutoDirectories);
        }

        private static bool MatchesManualRule(string raw, RuleRow row)
        {
            var entries = PolicyPaths.Exclusions(new[] { raw });
            return entries.Length == 1 && entries[0].FileOnly == row.FileOnly
                && String.Equals(entries[0].Path, row.Path, StringComparison.OrdinalIgnoreCase);
        }

        private void RemoveSelected()
        {
            var selected = exclusions.SelectedItem as RuleRow;
            if (selected == null) return;
            var updated = new System.Collections.Generic.List<string>(settings.Exclusions);
            if (updated.RemoveAll(value => MatchesManualRule(value, selected)) != 0)
                Apply(updated.ToArray(), settings.DisabledAutoDirectories);
        }

        private void Apply(string[] updatedExclusions, string[] updatedDisabled)
        {
            var oldExclusions = settings.Exclusions;
            var oldDisabled = settings.DisabledAutoDirectories;
            try
            {
                settings.Exclusions = updatedExclusions;
                settings.DisabledAutoDirectories = updatedDisabled;
                saveSettings();
            }
            catch (Exception ex)
            {
                settings.Exclusions = oldExclusions;
                settings.DisabledAutoDirectories = oldDisabled;
                TrayContext.ShowError(ex);
                return;
            }
            policy.UpdateExclusions(settings.Exclusions, settings.DisabledAutoDirectories);
            ReloadManual();
            UpdateView();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) timer.Dispose();
            base.Dispose(disposing);
        }
    }
}
