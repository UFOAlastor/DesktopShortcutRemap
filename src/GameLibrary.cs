using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DesktopShortcutRemap
{
    // One worker owns the scanner and its per-source last-good state.
    public sealed class GameLibrary
    {
        private const string WallpaperEngineManifest = "appmanifest_431960.acf";
        private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
        private readonly Func<string[]> findSteamRoots;
        private readonly string epicManifestDirectory;
        private readonly InstalledGameSource[] additionalSources;
        private string[] steamRoots = new string[0];
        private string[] directories = new string[0];
        private readonly Dictionary<string, string[]> steamLibraries = new Dictionary<string, string[]>(PathComparer);
        private readonly Dictionary<string, string[]> steamGames = new Dictionary<string, string[]>(PathComparer);
        private readonly Dictionary<string, string> wallpaperByLibrary = new Dictionary<string, string>(PathComparer);
        private string[] epicGames = new string[0];
        private bool epicScanned;

        public GameLibrary() : this(FindSteamRoots,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Epic\EpicGamesLauncher\Data\Manifests"), InstalledGameSource.WindowsSources()) { }

        internal GameLibrary(Func<string[]> findSteamRoots, string epicManifestDirectory, params InstalledGameSource[] additionalSources)
        {
            this.findSteamRoots = findSteamRoots;
            this.additionalSources = additionalSources;
            this.epicManifestDirectory = epicManifestDirectory;
            Status = Ui.Get("Unscanned");
        }

        public string[] Directories { get { return (string[])directories.Clone(); } }
        internal string[] DefaultAllowedDirectories { get { return Sorted(wallpaperByLibrary.Values); } }
        public string Status { get; private set; }

        public void Scan()
        {
            var status = new List<string>();
            var activeLibraries = new HashSet<string>(PathComparer);
            try { steamRoots = findSteamRoots(); }
            catch (Exception e) { status.Add(Failed(Ui.Get("SteamDiscovery"), e)); }
            if (steamRoots.Length == 0) status.Add(Ui.Get("NoSteam"));

            RemoveInactive(steamLibraries, new HashSet<string>(steamRoots, PathComparer));
            foreach (string root in steamRoots)
            {
                string[] libraries;
                activeLibraries.Add(root);
                try { steamLibraries[root] = ReadSteamLibraries(root); }
                catch (FileNotFoundException e)
                {
                    if (steamLibraries.ContainsKey(root)) status.Add(Failed(Ui.Format("SteamList", root), e));
                    else status.Add(Ui.Format("SteamMainOnly", root));
                }
                catch (Exception e) { status.Add(Failed(Ui.Format("SteamList", root), e)); }
                if (steamLibraries.TryGetValue(root, out libraries)) activeLibraries.UnionWith(libraries);
            }

            RemoveInactive(steamGames, activeLibraries);
            RemoveInactive(wallpaperByLibrary, activeLibraries);
            var result = new HashSet<string>(PathComparer);
            foreach (string library in Sorted(activeLibraries))
            {
                string[] games;
                try
                {
                    string wallpaper;
                    games = ReadSteamGames(library, out wallpaper);
                    steamGames[library] = games;
                    if (wallpaper == null) wallpaperByLibrary.Remove(library);
                    else wallpaperByLibrary[library] = wallpaper;
                    status.Add(Ui.Format("GameCount", "Steam " + library, games.Length));
                }
                catch (Exception e) { status.Add(Failed("Steam " + library, e)); }
                if (steamGames.TryGetValue(library, out games)) result.UnionWith(games);
            }

            try
            {
                epicGames = ReadEpicGames(epicManifestDirectory);
                epicScanned = true;
                status.Add(Ui.Format("GameCount", "Epic", epicGames.Length));
            }
            catch (DirectoryNotFoundException e)
            {
                status.Add(epicScanned ? Failed("Epic", e) : Ui.Get("EpicMissing"));
            }
            catch (Exception e) { status.Add(Failed("Epic", e)); }
            result.UnionWith(epicGames);
            foreach (var source in additionalSources) source.Collect(result, status);
            directories = Sorted(result);
            Status = Ui.Format("LastScan", DateTime.Now.ToString("G", CultureInfo.CurrentCulture)) +
                Environment.NewLine + String.Join(Environment.NewLine, status.ToArray());
        }

        private static string Failed(string source, Exception exception)
        {
            return Ui.Format("SourceError", source, exception.Message);
        }

        private static void RemoveInactive<T>(Dictionary<string, T> cache, HashSet<string> active)
        {
            foreach (string key in new List<string>(cache.Keys))
                if (!active.Contains(key)) cache.Remove(key);
        }

        private static string[] Sorted(IEnumerable<string> paths)
        {
            var sorted = new List<string>(paths);
            sorted.Sort(PathComparer);
            return sorted.ToArray();
        }

        private static string[] FindSteamRoots()
        {
            var roots = new HashSet<string>(PathComparer);
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                AddSteamRoot(roots, key, "SteamPath");
            foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                using (var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var key = hive.OpenSubKey(@"Software\Valve\Steam"))
                    AddSteamRoot(roots, key, "InstallPath");
            }
            if (roots.Count == 0)
            {
                string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                if (programs.Length != 0)
                {
                    string root = Path.Combine(programs, "Steam");
                    if (File.Exists(Path.Combine(root, "steam.exe"))) roots.Add(root);
                }
            }
            return Sorted(roots);
        }

        private static void AddSteamRoot(HashSet<string> roots, RegistryKey key, string value)
        {
            if (key == null) return;
            var installed = key.GetValue(value) as string;
            if (String.IsNullOrEmpty(installed)) return;
            string root = PolicyPaths.Normalize(installed);
            if (root == null) throw new InvalidDataException(Ui.Get("BadSteamRoot"));
            roots.Add(root);
        }

        private static string[] ReadSteamLibraries(string root)
        {
            string path = Path.Combine(root, @"steamapps\libraryfolders.vdf");
            Dictionary<string, object> file = ReadVdf(path);
            var libraries = new HashSet<string>(PathComparer);
            foreach (var entry in RequiredObject(file, "libraryfolders"))
            {
                uint id;
                if (!UInt32.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out id)) continue;
                var legacyPath = entry.Value as string;
                var record = entry.Value as Dictionary<string, object>;
                string directory = PolicyPaths.Normalize(record == null ? legacyPath : RequiredString(record, "path"));
                if (directory == null) throw new InvalidDataException(Ui.Format("BadSteamLibrary", path));
                libraries.Add(directory);
            }
            return Sorted(libraries);
        }

        private static string[] ReadSteamGames(string library, out string wallpaper)
        {
            wallpaper = null;
            string steamapps = Path.Combine(library, "steamapps");
            string common = Path.Combine(steamapps, "common");
            var games = new HashSet<string>(PathComparer);
            foreach (string file in Directory.EnumerateFiles(steamapps, "appmanifest_*.acf"))
            {
                if (!Path.GetExtension(file).Equals(".acf", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    string relative = RequiredString(RequiredObject(ReadVdf(file), "AppState"), "installdir");
                    if (Path.IsPathRooted(relative)) throw new InvalidDataException(Ui.Get("RelativeGame"));
                    string game = PolicyPaths.Normalize(Path.Combine(common, relative));
                    if (game == null || !PolicyPaths.IsDescendant(game, common))
                        throw new InvalidDataException(Ui.Get("OutsideSteam"));
                    games.Add(game);
                    if (Path.GetFileName(file).Equals(WallpaperEngineManifest, StringComparison.OrdinalIgnoreCase))
                        wallpaper = game;
                }
                catch (Exception e) { throw new InvalidDataException(Path.GetFileName(file) + ": " + e.Message, e); }
            }
            return Sorted(games);
        }

        private static string[] ReadEpicGames(string manifestDirectory)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = MaximumTextLength, RecursionLimit = 32 };
            var games = new HashSet<string>(PathComparer);
            foreach (string file in Directory.EnumerateFiles(manifestDirectory, "*.item"))
            {
                if (!Path.GetExtension(file).Equals(".item", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var manifest = serializer.DeserializeObject(ReadText(file)) as Dictionary<string, object>;
                    if (manifest == null) throw new InvalidDataException(Ui.Get("BadEpicManifest"));
                    if (IsTrue(manifest, "bIsIncompleteInstall")) continue;
                    string directory = PolicyPaths.Normalize(RequiredString(manifest, "InstallLocation"));
                    if (directory == null || directory.Length == Path.GetPathRoot(directory).Length)
                        throw new InvalidDataException(Ui.Get("BadEpicDir"));
                    games.Add(directory);
                }
                catch (Exception e) { throw new InvalidDataException(Path.GetFileName(file) + ": " + e.Message, e); }
            }
            return Sorted(games);
        }

        private static bool IsTrue(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) && value is bool && (bool)value;
        }

        private static Dictionary<string, object> ReadVdf(string path)
        {
            try { return new VdfReader(ReadText(path)).Parse(); }
            catch (InvalidDataException e) { throw new InvalidDataException(Path.GetFileName(path) + ": " + e.Message, e); }
        }

        private static string RequiredString(Dictionary<string, object> values, string key)
        {
            object value;
            string text = values.TryGetValue(key, out value) ? value as string : null;
            if (String.IsNullOrWhiteSpace(text)) throw new InvalidDataException(Ui.Format("InvalidField", key));
            return text;
        }

        private static Dictionary<string, object> RequiredObject(Dictionary<string, object> values, string key)
        {
            object value;
            var record = values.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
            if (record == null) throw new InvalidDataException(Ui.Format("InvalidObject", key));
            return record;
        }

        private const int MaximumTextLength = 8 * 1024 * 1024;

        private static string ReadText(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true))
            {
                var result = new StringBuilder();
                var buffer = new char[4096];
                int count;
                while ((count = reader.Read(buffer, 0, buffer.Length)) != 0)
                {
                    if (result.Length + count > MaximumTextLength) throw new InvalidDataException(Ui.Get("ManifestLimit"));
                    result.Append(buffer, 0, count);
                }
                return result.ToString();
            }
        }

        private sealed class VdfReader
        {
            private readonly string text;
            private int index;

            internal VdfReader(string text) { this.text = text; }
            internal Dictionary<string, object> Parse() { return Object(false, 0); }

            private Dictionary<string, object> Object(bool nested, int depth)
            {
                if (depth > 32) throw new InvalidDataException(Ui.Get("VdfDepth"));
                var values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                while (true)
                {
                    SkipSpace();
                    if (index == text.Length)
                    {
                        if (nested) throw new InvalidDataException(Ui.Get("VdfUnclosed"));
                        return values;
                    }
                    if (text[index] == '}')
                    {
                        if (!nested) throw new InvalidDataException(Ui.Get("VdfBrace"));
                        index++;
                        return values;
                    }
                    string key = Token();
                    SkipSpace();
                    object value;
                    if (index < text.Length && text[index] == '{')
                    {
                        index++;
                        value = Object(true, depth + 1);
                    }
                    else value = Token();
                    if (values.ContainsKey(key)) throw new InvalidDataException(Ui.Format("VdfDuplicate", key));
                    values.Add(key, value);
                }
            }

            private string Token()
            {
                if (index >= text.Length || text[index] == '{' || text[index] == '}')
                    throw new InvalidDataException(Ui.Get("VdfKey"));
                if (text[index] != '"')
                {
                    int start = index;
                    while (index < text.Length && !Char.IsWhiteSpace(text[index]) && text[index] != '{' && text[index] != '}' && text[index] != '"')
                        index++;
                    return text.Substring(start, index - start);
                }
                index++;
                var token = new StringBuilder();
                while (index < text.Length)
                {
                    char value = text[index++];
                    if (value == '"') return token.ToString();
                    if (value == '\\' && index < text.Length && (text[index] == '\\' || text[index] == '"')) value = text[index++];
                    token.Append(value);
                }
                throw new InvalidDataException(Ui.Get("VdfString"));
            }

            private void SkipSpace()
            {
                while (index < text.Length)
                {
                    if (Char.IsWhiteSpace(text[index])) { index++; continue; }
                    if (text[index] != '/' || index + 1 >= text.Length || text[index + 1] != '/') return;
                    index += 2;
                    while (index < text.Length && text[index] != '\r' && text[index] != '\n') index++;
                }
            }
        }
    }
}
