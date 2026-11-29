using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DesktopShortcutRemap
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

            if (args.Length == 1 && args[0] == "--register-login")
            {
                try { Startup.AdoptRegistration(); Startup.Set(true); }
                catch { Environment.ExitCode = 1; }
                return;
            }

            bool created;
            using (var instance = new Mutex(true, @"Local\" + Product.LegacyName + ".81dd8bd2", out created))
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
                    MessageBox.Show(ex.Message, Ui.Get("AppName"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Environment.ExitCode = 1;
                }
                finally { instance.ReleaseMutex(); }
            }
        }

        internal static Icon LoadIcon(Size size)
        {
            using (var stream = typeof(Program).Assembly.GetManifestResourceStream("DesktopShortcutRemap.Icon"))
                return new Icon(stream, size);
        }

        private static int Diagnose(string output)
        {
            try
            {
                string warning;
                var settings = Settings.Load(out warning);
                Ui.Apply(settings.Language);
                using (var trayImage = LoadIcon(SystemInformation.SmallIconSize))
                using (var policy = new ForegroundPolicy())
                using (var hooks = new InputHooks(policy))
                {
                    policy.UpdateExclusions(settings.Exclusions, settings.DisabledAutoDirectories, settings.ForcedAutoExclusions);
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
        private readonly ToolStripMenuItem pause, startup;
        private readonly LanguageMenu language;
        private GameSettingsForm settingsForm;
        private readonly string loadWarning;

        public TrayContext(bool startPaused)
        {
            settings = Settings.Load(out loadWarning);
            Ui.Apply(settings.Language);
            try { Startup.AdoptRegistration(); }
            catch (Exception ex) { ShowError(ex); }
            policy = new ForegroundPolicy();
            policy.UpdateExclusions(settings.Exclusions, settings.DisabledAutoDirectories, settings.ForcedAutoExclusions);
            hooks = new InputHooks(policy) { Paused = startPaused || loadWarning != null, Mappings = new MappingTable(settings.Mappings),
                TaskViewSelectionEnabled = settings.TaskViewSelectionEnabled };
            try { hooks.Start(); }
            catch
            {
                hooks.Dispose();
                policy.Dispose();
                throw;
            }

            menu = new ContextMenuStrip();
            pause = Add("Pause", delegate { hooks.Paused = !hooks.Paused; UpdateTooltip(); });
            startup = Add("Startup", ToggleStartup);
            menu.Items.Add(new ToolStripSeparator());
            Add("Settings", ShowGames);
            language = new LanguageMenu(settings, settings.Save, delegate
            {
                UpdateMenu();
                UpdateTooltip();
                policy.Refresh();
            });
            menu.Items.Add(language);
            menu.Items.Add(new ToolStripSeparator());
            Add("Exit", ExitThread);
            menu.Opening += delegate { UpdateMenu(); };

            trayImage = Program.LoadIcon(SystemInformation.SmallIconSize);
            icon = new NotifyIcon { Icon = trayImage, ContextMenuStrip = menu, Visible = true };
            icon.DoubleClick += delegate { ShowGames(); };
            UpdateTooltip();
            if (loadWarning != null)
                icon.ShowBalloonTip(6000, Ui.Get("AppName"), Ui.Format("LoadWarning", loadWarning), ToolTipIcon.Warning);
        }

        private ToolStripMenuItem Add(string key, Action action)
        {
            var item = new ToolStripMenuItem(Ui.Get(key), null, delegate { action(); }) { Tag = key };
            menu.Items.Add(item);
            return item;
        }

        private void UpdateTooltip() { icon.Text = hooks.Paused ? Ui.Get("PausedTitle") : Ui.Get("AppName"); }

        private void UpdateMenu()
        {
            foreach (ToolStripItem item in menu.Items)
                if (item.Tag is string) item.Text = Ui.Get((string)item.Tag);
            language.Enabled = settingsForm == null;
            pause.Checked = hooks.Paused;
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
                    MessageBox.Show(Ui.Get("DisabledStartup"), Ui.Get("AppName"));
                    return;
                }
                Startup.Set(!Startup.PointsHere());
            }
            catch (Exception ex) { ShowError(ex); }
        }

        private void ShowGames()
        {
            if (settingsForm != null) { settingsForm.Activate(); return; }
            using (var windowImage = Program.LoadIcon(SystemInformation.IconSize))
            using (var form = new GameSettingsForm(settings, policy, hooks, loadWarning) { Icon = windowImage })
            {
                settingsForm = form;
                try { form.ShowDialog(); }
                finally { settingsForm = null; }
            }
        }

        internal static void ShowError(Exception ex)
        {
            MessageBox.Show(ex.Message, Ui.Get("AppName"), MessageBoxButtons.OK, MessageBoxIcon.Error);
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

    internal sealed class LanguageMenu : ToolStripMenuItem
    {
        internal LanguageMenu(Settings settings, Action save, Action changed) : base("Language / 语言")
        {
            foreach (string code in new[] { Ui.SystemLanguage, Ui.Chinese, Ui.English })
            {
                var item = new ToolStripMenuItem { Tag = code, Checked = settings.Language == code };
                item.Text = code == Ui.SystemLanguage ? Ui.Get("SystemLanguage") : code == Ui.Chinese ? "简体中文" : "English";
                item.Click += delegate
                {
                    string previous = settings.Language;
                    if (previous == code) return;
                    settings.Language = code;
                    try { save(); }
                    catch (Exception ex) { settings.Language = previous; TrayContext.ShowError(ex); return; }
                    Ui.Apply(code);
                    foreach (ToolStripMenuItem choice in DropDownItems)
                        choice.Checked = (string)choice.Tag == code;
                    DropDownItems[0].Text = Ui.Get("SystemLanguage");
                    changed();
                };
                DropDownItems.Add(item);
            }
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
            Text = Ui.Get("AppName");
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            BackColor = SystemColors.Window;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(680, 510);
            MinimumSize = new Size(530, 390);

            var layout = NewLayout(2, 16);
            var heading = new Label { Text = Ui.Get("AppName"), AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
            heading.Font = new Font(Font.FontFamily, 16, FontStyle.Bold);
            heading.Disposed += delegate { heading.Font.Dispose(); };
            layout.Controls.Add(heading, 0, 0);
            var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
            layout.Controls.Add(tabs, 0, 1);
            Controls.Add(layout);

            var mappingTab = new TabPage(Ui.Get("Mappings")) { Padding = new Padding(8), UseVisualStyleBackColor = true };
            mappingTab.Controls.Add(new MappingPanel(settings, hooks, this.saveSettings));
            tabs.TabPages.Add(mappingTab);
            var autoTab = new TabPage(Ui.Get("AutoExclusions")) { Padding = new Padding(8), UseVisualStyleBackColor = true };
            automatic.AccessibleName = Ui.Get("DetectedGames");
            automaticPath.AccessibleName = Ui.Get("SelectedPath");
            var autoLayout = NewLayout(4, 1);
            allow = Button(Ui.Get("AllowSelected"), delegate { SetAutomaticExclusion(false); });
            restore = Button(Ui.Get("RestoreAuto"), delegate { SetAutomaticExclusion(true); });
            autoLayout.Controls.Add(automaticHint, 0, 0);
            autoLayout.Controls.Add(automatic, 0, 1);
            autoLayout.Controls.Add(automaticPath, 0, 2);
            autoLayout.Controls.Add(Buttons(allow, restore, Button(Ui.Get("Refresh"), delegate { policy.Refresh(); })), 0, 3);
            autoTab.Controls.Add(autoLayout);
            tabs.TabPages.Add(autoTab);

            var manualTab = new TabPage(Ui.Get("ManualExclusions")) { Padding = new Padding(8), UseVisualStyleBackColor = true };
            exclusions.AccessibleName = Ui.Get("ManualRules");
            var manualLayout = NewLayout(3, 1);
            remove = Button(Ui.Get("RemoveSelected"), RemoveSelected);
            manualLayout.Controls.Add(manualHint, 0, 0);
            manualLayout.Controls.Add(exclusions, 0, 1);
            manualLayout.Controls.Add(Buttons(Button(Ui.Get("AddExe"), AddExecutable), Button(Ui.Get("AddFolder"), AddDirectory), remove), 0, 2);
            manualTab.Controls.Add(manualLayout);
            tabs.TabPages.Add(manualTab);

            var statusTab = new TabPage(Ui.Get("Status")) { Padding = new Padding(8), UseVisualStyleBackColor = true };
            statusTab.Controls.Add(report);
            tabs.TabPages.Add(statusTab);
            automatic.SelectedIndexChanged += delegate { UpdateButtons(); };
            exclusions.SelectedIndexChanged += delegate { UpdateButtons(); };
            ReloadManual();
            UpdateView();
            timer.Tick += delegate { UpdateView(); };
            tabs.SelectedIndexChanged += delegate
            {
                timer.Enabled = tabs.SelectedTab == autoTab || tabs.SelectedTab == statusTab;
                if (timer.Enabled) UpdateView();
            };
        }

        internal static Button Button(string text, Action click, bool primary = false)
        {
            var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.System, Padding = new Padding(5, 2, 5, 2) };
            if (!SystemInformation.HighContrast)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = primary ? SystemColors.Highlight : SystemColors.ControlLight;
                button.BackColor = primary ? SystemColors.Highlight : SystemColors.Window;
                button.ForeColor = primary ? SystemColors.HighlightText : SystemColors.WindowText;
            }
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

        internal static FlowLayoutPanel Buttons(params Button[] buttons)
        {
            var row = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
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
            paths.UnionWith(settings.ForcedAutoExclusions);
            var rows = new System.Collections.Generic.List<RuleRow>();
            foreach (string path in paths)
            {
                bool isDetected = detected.Contains(path);
                bool isDisabled = disabled.Contains(path);
                string name = Path.GetFileName(path);
                if (String.IsNullOrEmpty(name)) name = path;
                string state = isDisabled ? Ui.Get("Allowed") : Ui.Get("Excluded");
                if (!isDetected) state += Ui.Get("NotDetected");
                rows.Add(new RuleRow(path, false, isDisabled, state + "  |  " + name));
            }
            ReplaceRows(automatic, rows.ToArray());
            automaticHint.Text = detected.Count == 0 ? Ui.Get("NoGames")
                : Ui.Format("DetectedCount", detected.Count);
            string text = hooks.Status + Environment.NewLine + snapshot.Status;
            if (warning != null) text = Ui.Format("LoadWarning", warning) + Environment.NewLine + text;
            if (!String.Equals(report.Text, text, StringComparison.Ordinal)) report.Text = text;
            UpdateButtons();
        }

        private void ReloadManual()
        {
            var rows = new System.Collections.Generic.List<RuleRow>();
            foreach (var entry in PolicyPaths.Exclusions(settings.Exclusions))
            {
                var row = new RuleRow(entry.Path, entry.FileOnly, false,
                    (entry.FileOnly ? Ui.Get("Executable") : Ui.Get("Directory")) + "  |  " + entry.Path);
                if (!rows.Exists(existing => existing.SameKey(row))) rows.Add(row);
            }
            ReplaceRows(exclusions, rows.ToArray());
            manualHint.Text = rows.Count == 0 ? Ui.Get("NoManualRules")
                : Ui.Format("ManualCount", rows.Count);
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
            var forced = new System.Collections.Generic.HashSet<string>(settings.ForcedAutoExclusions, StringComparer.OrdinalIgnoreCase);
            bool allowedByDefault = Array.Exists(policy.GetGameSettingsSnapshot().DefaultAllowedDirectories,
                path => String.Equals(path, selected.Path, StringComparison.OrdinalIgnoreCase));
            updated.Remove(selected.Path);
            forced.Remove(selected.Path);
            if (enabled && allowedByDefault) forced.Add(selected.Path);
            if (!enabled && !allowedByDefault) updated.Add(selected.Path);
            Apply(settings.Exclusions, new System.Collections.Generic.List<string>(updated).ToArray(),
                new System.Collections.Generic.List<string>(forced).ToArray());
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
            using (var picker = new OpenFileDialog { Filter = Ui.Get("ExeFilter") + "|*.exe", CheckFileExists = true })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                if (!picker.FileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    MessageBox.Show(this, Ui.Get("ChooseExe"), Text);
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
            Apply(updated.ToArray(), settings.DisabledAutoDirectories, settings.ForcedAutoExclusions);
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
                Apply(updated.ToArray(), settings.DisabledAutoDirectories, settings.ForcedAutoExclusions);
        }

        private void Apply(string[] updatedExclusions, string[] updatedDisabled, string[] updatedForced)
        {
            var oldExclusions = settings.Exclusions;
            var oldDisabled = settings.DisabledAutoDirectories;
            var oldForced = settings.ForcedAutoExclusions;
            try
            {
                settings.Exclusions = updatedExclusions;
                settings.DisabledAutoDirectories = updatedDisabled;
                settings.ForcedAutoExclusions = updatedForced;
                saveSettings();
            }
            catch (Exception ex)
            {
                settings.Exclusions = oldExclusions;
                settings.DisabledAutoDirectories = oldDisabled;
                settings.ForcedAutoExclusions = oldForced;
                TrayContext.ShowError(ex);
                return;
            }
            policy.UpdateExclusions(settings.Exclusions, settings.DisabledAutoDirectories, settings.ForcedAutoExclusions);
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
