using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace DesktopShortcutRemap
{
    internal static class GameSettingsSmoke
    {
        internal static void Run(string screenshotDirectory)
        {
            Application.EnableVisualStyles();
            string fixture = Path.Combine(Path.GetTempPath(), "remap-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(fixture);
            try
            {
                File.WriteAllText(Path.Combine(fixture, "example.item"), @"{""InstallLocation"":""C:\\ExampleGame""}");
                CheckSettingsWindow(new GameLibrary(() => new string[0], fixture), screenshotDirectory);
            }
            finally { Directory.Delete(fixture, true); }
        }

        private static void CheckSettingsWindow(GameLibrary library, string screenshotDirectory)
        {
            using (var policy = new ForegroundPolicy(library))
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
                Check(snapshot.DetectedDirectories.Length != 0, "Fixture library should be visible.");
                int saves = 0;
                using (var form = new GameSettingsForm(settings, policy, hooks, null, delegate { saves++; }))
                {
                    form.Show();
                    Application.DoEvents();
                    Check(form.ControlBox && !Walk(form).OfType<Button>().Any(button => button.Text == "关闭"),
                        "Only the normal window close control is present.");
                    var tabs = Find<TabControl>(form);
                    var mappings = Find<ListView>(tabs.TabPages[0]);
                    Check(tabs.SelectedIndex == 0 && mappings.Items.Count == 11, "Default tab shows the preset.");
                    Screenshot(form, screenshotDirectory, "mappings");
                    var edit = new System.Windows.Forms.Timer { Interval = 100 };
                    edit.Tick += delegate
                    {
                        var dialog = Application.OpenForms.OfType<MappingEditor>().FirstOrDefault();
                        if (dialog == null) return;
                        edit.Stop();
                        var fields = Walk(dialog).OfType<ComboBox>().ToArray();
                        fields.Single(field => field.AccessibleName == "触发键").Text = "Ctrl+Mouse4";
                        fields.Single(field => field.AccessibleName == "输出").Text = "F8";
                        Screenshot(dialog, screenshotDirectory, "editor");
                        Find<Button>(dialog, "保存").PerformClick();
                    };
                    using (edit)
                    {
                        edit.Start();
                        Find<Button>(tabs.TabPages[0], "添加").PerformClick();
                    }
                    Check(saves == 1 && mappings.Items.Count == 12 && settings.Mappings[11].To == "F8"
                        && hooks.Mappings.Find(PressKey.X1, Modifiers.RightControl).Key == 0x77,
                        "Saving a rule through the editor updates settings, the list, and the hook table.");
                    Find<Button>(tabs.TabPages[0], "删除").PerformClick();
                    Check(saves == 2 && mappings.Items.Count == 11, "Removing the new mapping updates the active table.");
                    saves = 0;
                    tabs.SelectedIndex = 1;
                    var auto = Find<ListBox>(tabs.TabPages[1]);
                    var detail = Find<TextBox>(tabs.TabPages[1]);
                    var allow = Find<Button>(tabs.TabPages[1], "对选中项启用改键");
                    var restore = Find<Button>(tabs.TabPages[1], "恢复自动排除");
                    Check(tabs.SelectedIndex == 1 && auto.Items.Count == snapshot.DetectedDirectories.Length && !allow.Enabled && !restore.Enabled,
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

                    tabs.SelectedIndex = 2;
                    var manual = Find<ListBox>(tabs.TabPages[2]);
                    var remove = Find<Button>(tabs.TabPages[2], "移除选中规则");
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

        private static void Screenshot(Form form, string directory, string name)
        {
            if (directory == null) return;
            form.Refresh();
            Application.DoEvents();
            Directory.CreateDirectory(directory);
            IntPtr source = GetDC(form.Handle);
            if (source == IntPtr.Zero) throw new InvalidOperationException("Cannot capture the settings window.");
            try
            {
                using (var image = new Bitmap(form.ClientSize.Width, form.ClientSize.Height))
                using (var graphics = Graphics.FromImage(image))
                {
                    IntPtr target = graphics.GetHdc();
                    try
                    {
                        if (!BitBlt(target, 0, 0, image.Width, image.Height, source, 0, 0, 0x00CC0020))
                            throw new InvalidOperationException("Cannot copy the settings window.");
                    }
                    finally { graphics.ReleaseHdc(target); }
                    image.Save(Path.Combine(directory, name + ".png"), ImageFormat.Png);
                }
            }
            finally { ReleaseDC(form.Handle, source); }
        }

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height,
            IntPtr source, int sx, int sy, int operation);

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
