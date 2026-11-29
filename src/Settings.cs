using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DesktopShortcutRemap
{
    internal static class Product
    {
        internal const string Name = "DesktopShortcutRemap";
        internal const string LegacyName = "DesktopGameRemap";
    }

    public sealed class Settings
    {
        private string[] disabledAutoDirectories = new string[0];
        private string[] forcedAutoExclusions = new string[0];

        private MappingRule[] mappings;

        public MappingRule[] Mappings
        {
            get { return mappings ?? MappingRule.Defaults(SideButton); }
            set { if (value == null) throw new ArgumentException(Ui.Get("NoMappings")); mappings = value; }
        }

        private string language = Ui.SystemLanguage;

        public string Language
        {
            get { return language; }
            set { language = Ui.Preference(value); }
        }

        public int SideButton { get; set; }
        public bool TaskViewSelectionEnabled { get; set; }
        public string[] Exclusions { get; set; }
        public string[] DisabledAutoDirectories
        {
            get { return (string[])disabledAutoDirectories.Clone(); }
            set { disabledAutoDirectories = PolicyPaths.NormalizeDirectories(value); }
        }

        public string[] ForcedAutoExclusions
        {
            get { return (string[])forcedAutoExclusions.Clone(); }
            set { forcedAutoExclusions = PolicyPaths.NormalizeDirectories(value); }
        }

        public Settings()
        {
            SideButton = 2;
            TaskViewSelectionEnabled = true;
            Exclusions = new string[0];
        }

        private static string DirectoryPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Product.Name); }
        }

        private static string SettingsPath { get { return Path.Combine(DirectoryPath, "settings.json"); } }

        internal static Settings Load(out string warning)
        {
            return LoadFrom(DirectoryPath, Path.Combine(Path.GetDirectoryName(DirectoryPath), Product.LegacyName), out warning);
        }

        internal static Settings LoadFrom(string directory, string legacyDirectory, out string warning)
        {
            warning = null;
            try
            {
                string json;
                try { json = File.ReadAllText(Path.Combine(directory, "settings.json")); }
                catch (FileNotFoundException) { json = File.ReadAllText(Path.Combine(legacyDirectory, "settings.json")); }
                catch (DirectoryNotFoundException) { json = File.ReadAllText(Path.Combine(legacyDirectory, "settings.json")); }
                var settings = new JavaScriptSerializer().Deserialize<Settings>(json);
                if (settings == null) throw new InvalidDataException(Ui.Get("EmptySettings"));
                settings.SideButton = settings.SideButton == 1 ? 1 : 2;
                settings.Exclusions = settings.Exclusions ?? new string[0];
                new MappingTable(settings.Mappings);
                return settings;
            }
            catch (FileNotFoundException) { return new Settings(); }
            catch (DirectoryNotFoundException) { return new Settings(); }
            catch (Exception ex)
            {
                warning = ex.Message;
                return new Settings();
            }
        }

        internal MappingTable SaveMappings(MappingRule[] rules, Action save)
        {
            var compiled = new MappingTable(rules);
            var previous = mappings;
            mappings = rules;
            try { save(); }
            catch { mappings = previous; throw; }
            return compiled;
        }

        internal void Save()
        {
            Directory.CreateDirectory(DirectoryPath);
            string staged = SettingsPath + ".new";
            File.WriteAllText(staged, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
            if (File.Exists(SettingsPath)) File.Replace(staged, SettingsPath, null);
            else File.Move(staged, SettingsPath);
        }
    }

    internal static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string Name = Product.Name;

        public static string Command { get { return "\"" + System.Windows.Forms.Application.ExecutablePath + "\""; } }

        public static bool PointsHere()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && String.Equals(key.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }

        public static bool DisabledByWindows()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(ApprovedKey))
            {
                var state = key == null ? null : key.GetValue(Name) as byte[];
                return state != null && state.Length > 0 && state[0] == 3;
            }
        }

        internal static void MigrateLegacy()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (key == null) return;
                string command = key.GetValue(Product.LegacyName) as string;
                if (command == null) return;
                string previous = command.Trim('"');
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string sameFolder = Path.Combine(Path.GetDirectoryName(System.Windows.Forms.Application.ExecutablePath), Product.LegacyName + ".exe");
                string oldDefault = Path.Combine(local, Product.LegacyName, Product.LegacyName + ".exe");
                if (!String.Equals(previous, sameFolder, StringComparison.OrdinalIgnoreCase)
                    && !String.Equals(previous, oldDefault, StringComparison.OrdinalIgnoreCase)) return;
                var current = key.GetValue(Name);
                if (current != null && !String.Equals(current as string, Command, StringComparison.OrdinalIgnoreCase)) return;
                using (var approval = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                {
                    var old = approval == null ? null : approval.GetValue(Product.LegacyName) as byte[];
                    if (old != null && approval.GetValue(Name) == null)
                        approval.SetValue(Name, old, RegistryValueKind.Binary);
                }
                key.SetValue(Name, Command, RegistryValueKind.String);
                key.DeleteValue(Product.LegacyName, false);
            }
        }

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                object existing = key.GetValue(Name);
                if (existing != null && !String.Equals(existing as string, Command, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(Ui.Get("StartupConflict"));
                if (enabled) key.SetValue(Name, Command, RegistryValueKind.String);
                else key.DeleteValue(Name, false);
            }
        }
    }
}
