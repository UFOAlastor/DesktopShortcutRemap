using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DesktopGameRemap
{
    internal static class GameSettingsSmoke
    {
        internal static void Run()
        {
            Application.EnableVisualStyles();
            using (var policy = new ForegroundPolicy())
            using (var hooks = new InputHooks(policy))
            {
                var settings = new Settings { Exclusions = new[] { @"C:\example\manual-test.exe" } };
                policy.UpdateExclusions(settings.Exclusions, settings.DisabledAutoDirectories);
                var snapshot = policy.GetGameSettingsSnapshot();
                for (int i = 0; snapshot.DetectedDirectories.Length == 0 && i < 60; i++)
                {
                    Thread.Sleep(50);
                    snapshot = policy.GetGameSettingsSnapshot();
                }
                Check(snapshot.DetectedDirectories.Length != 0, "UI smoke test requires a detected game library.");
                int saves = 0;
                using (var form = new GameSettingsForm(settings, policy, hooks, null, delegate { saves++; }))
                {
                    form.Show();
                    Application.DoEvents();
                    Check(form.ControlBox && !Walk(form).OfType<Button>().Any(button => button.Text == "关闭"),
                        "Only the normal window close control is present.");
                    var tabs = Find<TabControl>(form);
                    var auto = Find<ListBox>(tabs.TabPages[0]);
                    var detail = Find<TextBox>(tabs.TabPages[0]);
                    var allow = Find<Button>(tabs.TabPages[0], "对选中项启用改键");
                    var restore = Find<Button>(tabs.TabPages[0], "恢复自动排除");
                    Check(tabs.SelectedIndex == 0 && auto.Items.Count == snapshot.DetectedDirectories.Length && !allow.Enabled && !restore.Enabled,
                        "Automatic tab lists every discovered path and actions require selection.");
                    Check(auto.ClientSize.Height > 100, "Automatic list has visible row space.");
                    auto.SelectedIndex = 0;
                    string path = detail.Text;
                    Check(path.Length > 0 && allow.Enabled && !restore.Enabled, "Selection displays the path and enables allowing remapping.");
                    var selected = auto.SelectedItem;
                    Find<Button>(form, "刷新游戏库").PerformClick();
                    for (int i = 0; i < 24; i++) { Thread.Sleep(50); Application.DoEvents(); }
                    Check(ReferenceEquals(selected, auto.SelectedItem), "Refresh does not rebuild an unchanged list or lose selection.");
                    allow.PerformClick();
                    Check(saves == 1 && settings.DisabledAutoDirectories.Single() == path
                        && policy.GetGameSettingsSnapshot().DisabledAutoDirectories.Single() == path
                        && detail.Text == path && !allow.Enabled && restore.Enabled, "Selecting and allowing publishes an opt-out without losing selection.");
                    restore.PerformClick();
                    Check(saves == 2 && settings.DisabledAutoDirectories.Length == 0 && allow.Enabled && !restore.Enabled,
                        "Restoring clears the opt-out and keeps the selected row.");

                    tabs.SelectedIndex = 1;
                    var manual = Find<ListBox>(tabs.TabPages[1]);
                    var remove = Find<Button>(tabs.TabPages[1], "移除选中规则");
                    Check(manual.Items.Count == 1 && !remove.Enabled, "Manual tab lists the test rule.");
                    manual.SelectedIndex = 0;
                    Check(remove.Enabled, "Remove becomes enabled when a manual rule is selected.");
                    remove.PerformClick();
                    Check(saves == 3 && settings.Exclusions.Length == 0 && manual.Items.Count == 0 && !remove.Enabled,
                        "Removing the selected manual rule updates the view and settings.");
                    form.Close();
                }
            }
        }

        private static T Find<T>(Control root, string text = null) where T : Control
        {
            return Walk(root).OfType<T>().First(control => text == null || control.Text == text);
        }

        private static System.Collections.Generic.IEnumerable<Control> Walk(Control root)
        {
            foreach (Control child in root.Controls)
            {
                yield return child;
                foreach (Control descendant in Walk(child)) yield return descendant;
            }
        }

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }
    }
}
