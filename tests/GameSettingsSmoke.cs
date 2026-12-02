using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Linq;
using System.Globalization;
using System.Web.Script.Serialization;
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
                string steamApps = Directory.CreateDirectory(Path.Combine(fixture, "steamapps")).FullName;
                File.WriteAllText(Path.Combine(steamApps, "appmanifest_431960.acf"),
                    "\"AppState\" { \"installdir\" \"wallpaper_engine\" }");
                Check(Ui.Resolve(null, new CultureInfo("zh-TW")) == Ui.Chinese &&
                    Ui.Resolve("auto", new CultureInfo("de-DE")) == Ui.English &&
                    Ui.Resolve(Ui.English, new CultureInfo("zh-CN")) == Ui.English, "System language selection");
                var json = new JavaScriptSerializer();
                var settings = json.Deserialize<Settings>("{}");
                Check(settings.Language == Ui.SystemLanguage, "Existing settings follow the system language");
                int saves = 0, changes = 0;
                using (var menu = new LanguageMenu(settings, () => saves++, () => changes++))
                {
                    foreach (string code in new[] { Ui.Chinese, Ui.English })
                    {
                        var choice = menu.DropDownItems.OfType<ToolStripMenuItem>().Single(item => (string)item.Tag == code);
                        choice.PerformClick();
                        Check(choice.Checked && json.Deserialize<Settings>(json.Serialize(settings)).Language == code,
                            "Tray selection and persisted language match");
                        var output = screenshotDirectory == null ? null : Path.Combine(screenshotDirectory, code);
                        CheckSettingsWindow(new GameLibrary(() => new[] { fixture }, fixture), output, code);
                        Console.WriteLine("Settings UI passed for " + code);
                    }
                    menu.DropDownItems[0].PerformClick();
                    Check(settings.Language == Ui.SystemLanguage && saves == 3 && changes == 3, "Restore system language");
                }
            }
            finally { Directory.Delete(fixture, true); }
        }

        private static void CheckSettingsWindow(GameLibrary library, string screenshotDirectory, string code)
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
                    Check(form.ControlBox && !Walk(form).OfType<Button>().Any(button => button.DialogResult == DialogResult.Cancel),
                        "Only the normal window close control is present.");
                    var tabs = Find<TabControl>(form);
                    Check(tabs.TabPages[0].Text == (code == Ui.English ? "Mappings" : "映射")
                        && form.Text == (code == Ui.English ? "DesktopShortcutRemap" : "桌面快捷键映射"),
                        "Main window uses the selected language");
                    var selection = Find<CheckBox>(tabs.TabPages[0], Ui.Get("TaskViewSelection"));
                    Check(selection.Checked, "Task View side-button confirmation defaults on.");
                    selection.Checked = false;
                    var serializer = new System.Web.Script.Serialization.JavaScriptSerializer();
                    Check(!serializer.Deserialize<Settings>(serializer.Serialize(settings)).TaskViewSelectionEnabled
                        && !hooks.TaskViewSelectionEnabled && saves == 1, "Disabling confirmation is applied and saved.");
                    selection.Checked = true;
                    Check(settings.TaskViewSelectionEnabled && hooks.TaskViewSelectionEnabled && saves == 2, "Re-enabling confirmation is applied.");
                    saves = 0;
                    var mappings = Find<ListView>(tabs.TabPages[0]);
                    Check(tabs.SelectedIndex == 0 && mappings.Items.Count == 12, "Default tab shows the preset.");
                    Screenshot(form, screenshotDirectory, "mappings");
                    var edit = new System.Windows.Forms.Timer { Interval = 100 };
                    edit.Tick += delegate
                    {
                        var dialog = Application.OpenForms.OfType<MappingEditor>().FirstOrDefault();
                        if (dialog == null) return;
                        edit.Stop();
                        var fields = Walk(dialog).OfType<ComboBox>().ToArray();
                        var trigger = fields.Single(field => field.AccessibleName == Ui.Get("Trigger"));
                        var record = Find<Button>(trigger.Parent, Ui.Get("Record"));
                        record.Focus();
                        record.PerformClick();
                        var f8 = Message.Create(record.Handle, 0x100, (IntPtr)(int)Keys.F8, IntPtr.Zero);
                        Check(record.PreProcessMessage(ref f8) && trigger.Text == "F8", "Record a single key.");
                        record.Focus();
                        record.PerformClick();
                        var ctrlDown = Message.Create(record.Handle, 0x100, (IntPtr)0x11, (IntPtr)(0x1D << 16));
                        var ctrlUp = Message.Create(record.Handle, 0x101, (IntPtr)0x11, (IntPtr)(0x1D << 16));
                        Check(record.PreProcessMessage(ref ctrlDown) && trigger.Text == "F8", "Wait for release on a lone modifier.");
                        Check(record.PreProcessMessage(ref ctrlUp) && trigger.Text == "LeftCtrl", "Record left Ctrl on release.");
                        Click(Find<CheckBox>(trigger.Parent, "Shift"));
                        ChooseChord(trigger, "LeftCtrl+Shift+F8");
                        var output = fields.Single(field => field.AccessibleName == Ui.Get("Output"));
                        ChooseChord(output, "Tab");
                        Click(Find<CheckBox>(output.Parent, "Win"));
                        Check(output.Text == "Win+Tab", "Add a modifier after choosing the main key.");
                        var alt = Find<CheckBox>(output.Parent, "Alt");
                        Click(alt);
                        Click(alt);
                        Check(output.Text == "Win+Tab", "Removing one modifier preserves the other keys.");
                        Screenshot(dialog, screenshotDirectory, "editor");
                        Find<Button>(dialog, Ui.Get("Save")).PerformClick();
                    };
                    using (edit)
                    {
                        edit.Start();
                        Find<Button>(tabs.TabPages[0], Ui.Get("Add")).PerformClick();
                    }
                    var savedOutput = hooks.Mappings.Find((PressKey)Keys.F8, Modifiers.LeftControl | Modifiers.RightShift);
                    Check(saves == 1 && mappings.Items.Count == 13 && settings.Mappings[12].From == "LeftCtrl+Shift+F8"
                        && settings.Mappings[12].To == "Win+Tab" && savedOutput != null && savedOutput.Key == 9
                        && savedOutput.OutputModifiers(Modifiers.None) == Modifiers.LeftWin,
                        "Saving a rule through the editor updates settings, the list, and the hook table.");
                    Find<Button>(tabs.TabPages[0], Ui.Get("Delete")).PerformClick();
                    Check(saves == 2 && mappings.Items.Count == 12, "Removing the new mapping updates the active table.");
                    saves = 0;
                    tabs.SelectedIndex = 1;
                    var auto = Find<ListBox>(tabs.TabPages[1]);
                    var detail = Find<TextBox>(tabs.TabPages[1]);
                    var allow = Find<Button>(tabs.TabPages[1], Ui.Get("AllowSelected"));
                    var restore = Find<Button>(tabs.TabPages[1], Ui.Get("RestoreAuto"));
                    Check(tabs.SelectedIndex == 1 && auto.Items.Count == snapshot.DetectedDirectories.Length && !allow.Enabled && !restore.Enabled,
                        "Automatic tab lists every discovered path and actions require selection.");
                    Check(auto.ClientSize.Height > 100, "Automatic list has visible row space.");
                    auto.SelectedItem = auto.Items.Cast<object>().Single(item => item.ToString().EndsWith("ExampleGame"));
                    string path = detail.Text;
                    Check(path.Length > 0 && allow.Enabled && !restore.Enabled, "Selection displays the path and enables allowing remapping.");
                    var selected = auto.SelectedItem;
                    Find<Button>(form, Ui.Get("Refresh")).PerformClick();
                    for (int i = 0; i < 24; i++) { Thread.Sleep(50); Application.DoEvents(); }
                    Check(ReferenceEquals(selected, auto.SelectedItem), "Refresh does not rebuild an unchanged list or lose selection.");
                    allow.PerformClick();
                    Check(saves == 1 && settings.DisabledAutoDirectories.Single() == path
                        && policy.GetGameSettingsSnapshot().DisabledAutoDirectories.Contains(path)
                        && detail.Text == path && !allow.Enabled && restore.Enabled, "Selecting and allowing publishes an opt-out without losing selection.");
                    restore.PerformClick();
                    Check(saves == 2 && settings.DisabledAutoDirectories.Length == 0 && allow.Enabled && !restore.Enabled,
                        "Restoring clears the opt-out and keeps the selected row.");
                    auto.SelectedItem = auto.Items.Cast<object>().Single(item => item.ToString().EndsWith("wallpaper_engine"));
                    string wallpaper = detail.Text;
                    Check(!allow.Enabled && restore.Enabled && auto.SelectedItem.ToString().Contains(Ui.Get("Allowed")),
                        "Wallpaper Engine is listed with remapping enabled by default.");
                    restore.PerformClick();
                    var json = new JavaScriptSerializer();
                    var saved = json.Deserialize<Settings>(json.Serialize(settings));
                    Check(saved.ForcedAutoExclusions.Single() == wallpaper && allow.Enabled && !restore.Enabled,
                        "Excluding Wallpaper Engine persists the choice.");
                    policy.UpdateExclusions(saved.Exclusions, saved.DisabledAutoDirectories, saved.ForcedAutoExclusions);
                    Check(!policy.GetGameSettingsSnapshot().DisabledAutoDirectories.Contains(wallpaper),
                        "Reloading settings keeps Wallpaper Engine excluded.");
                    allow.PerformClick();
                    Check(settings.ForcedAutoExclusions.Length == 0 && !allow.Enabled && restore.Enabled,
                        "Re-enabling Wallpaper Engine restores its default.");

                    tabs.SelectedIndex = 2;
                    var manual = Find<ListBox>(tabs.TabPages[2]);
                    var remove = Find<Button>(tabs.TabPages[2], Ui.Get("RemoveSelected"));
                    Check(manual.Items.Count == 1 && !remove.Enabled, "Manual tab lists the test rule.");
                    manual.SelectedIndex = 0;
                    Check(remove.Enabled, "Remove becomes enabled when a manual rule is selected.");
                    remove.PerformClick();
                    Check(saves == 5 && settings.Exclusions.Length == 0 && manual.Items.Count == 0 && !remove.Enabled,
                        "Removing the selected manual rule updates the view and settings.");
                    tabs.SelectedIndex = 3;
                    string status = Find<TextBox>(tabs.TabPages[3]).Text;
                    Check(status.Contains(code == Ui.English ? "Not started" : "尚未启动")
                        && status.Contains(code == Ui.English ? "Last library scan:" : "上次扫描："),
                        "Hook and game library status use the selected language");
                    form.Close();
                }
            }
        }

        private static void Click(CheckBox box)
        { SendMessageW(box.Handle, 0x00F5 /* BM_CLICK */, IntPtr.Zero, IntPtr.Zero); }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr SendMessageW(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

        private static void ChooseChord(ComboBox field, string chord)
        {
            field.DroppedDown = true;
            Check(field.Items.Contains(chord), "Shortcut offered in the key list: " + chord);
            field.SelectedItem = chord;
            field.DroppedDown = false;
            Check(field.Text == chord, "Selected shortcut displayed: " + chord);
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
