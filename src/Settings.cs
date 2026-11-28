using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DesktopGameRemap
{
    public sealed class Settings
    {
        private string[] disabledAutoDirectories = new string[0];

        public int SideButton { get; set; }
        public string[] Exclusions { get; set; }
        public string[] DisabledAutoDirectories
        {
            get { return (string[])disabledAutoDirectories.Clone(); }
            set { disabledAutoDirectories = PolicyPaths.NormalizeDirectories(value); }
        }

        public Settings()
        {
            SideButton = 2;
            Exclusions = new string[0];
        }

        private static string DirectoryPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DesktopGameRemap"); }
        }

        private static string SettingsPath { get { return Path.Combine(DirectoryPath, "settings.json"); } }

        internal static Settings Load(out string warning)
        {
            warning = null;
            try
            {
                var settings = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(SettingsPath));
                if (settings == null) throw new InvalidDataException("配置为空。");
                settings.SideButton = settings.SideButton == 1 ? 1 : 2;
                settings.Exclusions = settings.Exclusions ?? new string[0];
                return settings;
            }
            catch (FileNotFoundException) { return new Settings(); }
            catch (DirectoryNotFoundException) { return new Settings(); }
            catch (Exception ex)
            {
                warning = "配置读取失败，已暂停映射：" + ex.Message;
                return new Settings();
            }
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
        private const string Name = "DesktopGameRemap";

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

        public static void Set(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) key.SetValue(Name, Command, RegistryValueKind.String);
                else key.DeleteValue(Name, false);
            }
        }
    }
}
