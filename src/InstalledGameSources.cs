using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace DesktopShortcutRemap
{
    // Each source keeps its own last successful scan. The hook never calls these readers.
    internal sealed class InstalledGameSource
    {
        private readonly string name;
        private readonly Func<IEnumerable<string>> read;
        private string[] previous = new string[0];

        internal InstalledGameSource(string name, Func<IEnumerable<string>> read)
        {
            this.name = name;
            this.read = read;
        }

        internal void Collect(HashSet<string> result, List<string> status)
        {
            try
            {
                var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string path in read())
                {
                    string directory = PolicyPaths.Normalize(path);
                    if (directory != null && directory.Length > Path.GetPathRoot(directory).Length)
                        found.Add(directory);
                }
                previous = new List<string>(found).ToArray();
                status.Add(Ui.Format("GameCount", name, previous.Length));
            }
            catch (Exception ex) { status.Add(Ui.Format("SourceError", name, ex.Message)); }
            result.UnionWith(previous);
        }

        internal static InstalledGameSource[] WindowsSources()
        {
            return new[] {
                new InstalledGameSource("GOG", () => RegistryGames(@"Software\GOG.com\Games", "path")),
                new InstalledGameSource("Ubisoft Connect", () => RegistryGames(@"Software\Ubisoft\Launcher\Installs", "InstallDir")),
                new InstalledGameSource("Xbox", XboxGames)
            };
        }

        private static IEnumerable<string> RegistryGames(string branch, string value)
        {
            foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
            using (var catalog = hive.OpenSubKey(branch))
                foreach (string path in ReadCatalog(catalog, value)) yield return path;
        }

        internal static IEnumerable<string> ReadCatalog(RegistryKey catalog, string value)
        {
            if (catalog == null) yield break;
            foreach (string record in catalog.GetSubKeyNames())
            {
                ulong id;
                if (!UInt64.TryParse(record, out id)) continue;
                using (var game = catalog.OpenSubKey(record))
                {
                    string path = game == null ? null : PolicyPaths.Normalize(game.GetValue(value) as string);
                    if (path == null || path.Length <= Path.GetPathRoot(path).Length || !Directory.Exists(path)) continue;
                    if (String.Equals(path, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
                        || String.Equals(path, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase)
                        || File.Exists(Path.Combine(path, "UbisoftConnect.exe")) || File.Exists(Path.Combine(path, "GalaxyClient.exe"))) continue;
                    yield return path;
                }
            }
        }

        private static IEnumerable<string> XboxGames()
        {
            foreach (var drive in DriveInfo.GetDrives())
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                    foreach (var path in XboxDrive(drive.RootDirectory.FullName)) yield return path;
        }

        internal static IEnumerable<string> XboxDrive(string root)
        {
            string relative = "XboxGames";
            string marker = Path.Combine(root, ".GamingRoot");
            if (File.Exists(marker))
            {
                using (var file = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new BinaryReader(file))
                {
                    if (file.Length < 12 || file.Length > 65536 || file.Length % 2 != 0 ||
                        reader.ReadUInt32() != 0x58424752 || reader.ReadUInt32() != 1)
                        throw new InvalidDataException(Ui.Get("BadGamingRoot"));
                    relative = new UnicodeEncoding(false, false, true).GetString(reader.ReadBytes((int)file.Length - 8)).TrimEnd('\0');
                }
            }
            if (String.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.IndexOf(':') >= 0)
                throw new InvalidDataException(Ui.Get("BadXboxPath"));
            foreach (string component in relative.Split('\\', '/'))
                if (component.Length == 0 || component == "." || component == ".." || component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException(Ui.Get("BadXboxPath"));
            string library = Path.Combine(root, relative);
            if (!Directory.Exists(library)) yield break;
            foreach (string game in Directory.EnumerateDirectories(library))
            {
                string content = Path.Combine(game, "Content");
                if (File.Exists(Path.Combine(content, "MicrosoftGame.config"))) yield return content;
            }
        }
    }
}
