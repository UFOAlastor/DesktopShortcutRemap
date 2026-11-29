using System;
using System.IO;
using System.Collections.Generic;
using System.Text;
using Microsoft.Win32;
using System.Web.Script.Serialization;

namespace DesktopShortcutRemap
{
    internal static class PolicyTests
    {
        internal static void Run()
        {
            TestPaths();
            TestAutoOptOuts();
            TestSettingsJson();
            TestLibraryScan();
            TestAdditionalSources();
        }

        private static void TestPaths()
        {
            var directories = new[] { @"C:\Games\Game" };
            var exclusions = PolicyPaths.Exclusions(new[] { @"C:/Manual/Tools/", @"C:\Apps\Skip.exe", @"C:\Manual\Folder.exe\", @"C:relative", @"\relative" });
            Check(exclusions.Length == 3, "Invalid exclusions are ignored.");
            Check(PolicyPaths.IsExcluded(@"c:\GAMES\game\bin\game.exe", directories, exclusions), "Nested game process matches case-insensitively.");
            Check(!PolicyPaths.IsExcluded(@"C:\Games\Game2\game.exe", directories, exclusions), "Sibling name sharing a prefix is not excluded.");
            Check(PolicyPaths.IsExcluded(@"C:\Manual\Tools\a.exe", directories, exclusions), "Manual directory matches descendants.");
            Check(!PolicyPaths.IsExcluded(@"C:\Manual\Tools2\a.exe", directories, exclusions), "Manual directory uses a component boundary.");
            Check(PolicyPaths.IsExcluded(@"C:\Apps\skip.exe", directories, exclusions), "Manual executable matches exactly ignoring case.");
            Check(!PolicyPaths.IsExcluded(@"C:\Apps\Skip.exe\a.exe", directories, exclusions), "Manual executable does not match a directory subtree.");
            Check(PolicyPaths.IsExcluded(@"C:\Manual\Folder.exe\a.exe", directories, exclusions), "Directory with an .exe suffix can be explicitly marked with a trailing slash.");
            Check(PolicyPaths.Normalize(@"\\?\C:\Games\Game\bin\..\") == @"C:\Games\Game", "Extended prefix, trailing slash and dot segments normalize.");
            Check(PolicyPaths.Normalize(@"\\?\UNC\Server\Share\Game") == @"\\Server\Share\Game", "Extended UNC prefix normalizes.");
            Check(!PolicyPaths.IsDescendant(@"C:\Games\Game", @"C:\Games\Game"), "A directory is not its own descendant.");
            Check(PolicyPaths.IsDescendant(@"C:\Test.exe", @"C:\"), "Drive root matches a direct child.");
        }

        private static void TestAutoOptOuts()
        {
            var detected = new[] { @"C:\Games\Game", @"C:\Games\Game2", @"C:\Games\Game\Expansion" };
            var disabled = PolicyPaths.NormalizeDirectories(new[] { @"c:/games/GAME/bin/../", @"C:\Games\Game", @"C:\Games\Offline", @"C:\Games", @"relative", null });
            var effective = PolicyPaths.EffectiveAutoDirectories(detected, disabled);
            var none = PolicyPaths.Exclusions(null);
            const string gameExe = @"C:\Games\Game\game.exe";
            Check(disabled.Length == 3, "Opt-outs reject invalid paths and collapse normalized case-insensitive duplicates.");
            Check(!PolicyPaths.IsExcluded(gameExe, effective, none), "An exact normalized auto opt-out permits remapping in that game.");
            Check(PolicyPaths.IsExcluded(@"C:\Games\Game2\game.exe", effective, none), "A sibling remains excluded even if its parent has an opt-out.");
            Check(PolicyPaths.IsExcluded(@"C:\Games\Game\Expansion\game.exe", effective, none), "A separately discovered descendant stays excluded.");
            Check(PolicyPaths.IsExcluded(gameExe, effective, PolicyPaths.Exclusions(new[] { @"c:\games\GAME\GAME.exe" })), "An exact manual executable exclusion overrides the opt-out.");
            Check(PolicyPaths.IsExcluded(gameExe, effective, PolicyPaths.Exclusions(new[] { @"c:\games\GAME\" })), "A manual directory exclusion overrides the opt-out.");
            Check(detected.Length == 3 && detected[0] == @"C:\Games\Game", "Filtering preserves the raw detection list.");

            var rescanned = PolicyPaths.EffectiveAutoDirectories(new[] { @"C:\Games\Offline", @"C:\Games\New" }, disabled);
            Check(rescanned.Length == 1 && rescanned[0] == @"C:\Games\New", "An undetected opt-out takes effect if the directory appears in a later scan.");
            var restored = PolicyPaths.EffectiveAutoDirectories(detected, PolicyPaths.NormalizeDirectories(null));
            Check(PolicyPaths.IsExcluded(gameExe, restored, none), "Clearing the opt-out restores automatic exclusion.");
        }

        private static void TestSettingsJson()
        {
            var serializer = new JavaScriptSerializer();
            var old = serializer.Deserialize<Settings>(@"{""SideButton"":1,""Exclusions"":[""C:\\Apps\\Skip.exe""]}");
            Check(old.SideButton == 1 && old.Exclusions.Length == 1 && old.Exclusions[0] == @"C:\Apps\Skip.exe"
                && old.DisabledAutoDirectories.Length == 0, "Old JSON keeps manual settings and defaults to no opt-outs.");
            var explicitNull = serializer.Deserialize<Settings>("{\"DisabledAutoDirectories\":null}");
            Check(explicitNull.DisabledAutoDirectories.Length == 0, "Explicit null JSON means no opt-outs.");

            var requested = new[] { @"C:/Games/Game/bin/../", @"c:\games\GAME\", @"D:\Offline\Game" };
            old.DisabledAutoDirectories = requested;
            requested[0] = "mutated";
            var copy = old.DisabledAutoDirectories;
            copy[0] = "mutated";
            var loaded = serializer.Deserialize<Settings>(serializer.Serialize(old));
            var persisted = loaded.DisabledAutoDirectories;
            Check(persisted.Length == 2 && persisted[0] == @"C:\Games\Game" && persisted[1] == @"D:\Offline\Game",
                "JSON round trip preserves normalized opt-outs, including offline directories.");
            Check(loaded.SideButton == 1 && loaded.Exclusions.Length == 1 && loaded.Exclusions[0] == @"C:\Apps\Skip.exe",
                "Opt-out persistence does not modify older settings.");
        }

        private static void TestLibraryScan()
        {
            string sandbox = Path.Combine(Path.GetTempPath(), "dgr-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sandbox);
            try
            {
                string steam = Path.Combine(sandbox, "Steam");
                string other = Path.Combine(sandbox, "Second Steam library");
                string epic = Path.Combine(sandbox, "Epic manifests");
                Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
                Directory.CreateDirectory(Path.Combine(other, "steamapps"));
                Directory.CreateDirectory(epic);
                string folders = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
                string first = Path.Combine(steam, @"steamapps\appmanifest_1.acf");
                string second = Path.Combine(other, @"steamapps\appmanifest_2.acf");
                string epicManifest = Path.Combine(epic, "sample.item");
                string epicGame = Path.Combine(sandbox, "Epic game");
                File.WriteAllText(folders, "// current format\n\"libraryfolders\" { \"0\" { \"path\" " + Quote(steam) +
                    " \"apps\" { \"1\" \"12345\" } } \"1\" { \"path\" " + Quote(other) + " } }");
                WriteSteamGame(first, "Game One");
                WriteSteamGame(second, "Game Two");
                WriteSteamGame(Path.Combine(other, @"steamapps\appmanifest_431960.acf"), "wallpaper_engine");
                File.WriteAllText(epicManifest, new JavaScriptSerializer().Serialize(new { InstallLocation = epicGame }));
                File.WriteAllText(Path.Combine(epic, "incomplete.item"), "{\"bIsIncompleteInstall\": true}");

                bool registryUnavailable = false;
                var scanner = new GameLibrary(delegate
                {
                    if (registryUnavailable) throw new IOException("simulated registry failure");
                    return new[] { steam };
                }, epic);
                scanner.Scan();
                string firstGame = Path.Combine(steam, @"steamapps\common\Game One");
                string wallpaper = Path.Combine(other, @"steamapps\common\wallpaper_engine");
                string secondGame = Path.Combine(other, @"steamapps\common\Game Two");
                CheckDirectories(scanner, firstGame, secondGame, wallpaper, epicGame);
                Check(scanner.DefaultAllowedDirectories.Length == 1 && scanner.DefaultAllowedDirectories[0] == wallpaper,
                    "Only Wallpaper Engine is allowed by default in the secondary Steam library.");
                var copy = scanner.Directories;
                copy[0] = "mutated";
                CheckDirectories(scanner, firstGame, secondGame, wallpaper, epicGame);

                File.WriteAllText(folders, "\"LibraryFolders\" { \"1\" " + Quote(other) + " }");
                scanner.Scan();
                CheckDirectories(scanner, firstGame, secondGame, wallpaper, epicGame);
                Check(scanner.Status.IndexOf("failed", StringComparison.OrdinalIgnoreCase) < 0, "Legacy Steam format succeeds.");

                registryUnavailable = true;
                File.WriteAllText(folders, "\"LibraryFolders\" { ");
                Directory.Move(other, other + " offline");
                File.WriteAllText(epicManifest, "not JSON");
                WriteSteamGame(first, "New Game");
                scanner.Scan();
                string updated = Path.Combine(steam, @"steamapps\common\New Game");
                CheckDirectories(scanner, updated, secondGame, wallpaper, epicGame);
                Check(Array.IndexOf(scanner.DefaultAllowedDirectories, wallpaper) >= 0, "Offline library retains its defaults.");
                Check(scanner.Status.Contains("simulated registry failure") && scanner.Status.Contains("previous results kept"), "Scan failures are reported.");

                File.Delete(folders);
                WriteSteamGame(first, @"..\escaped");
                scanner.Scan();
                CheckDirectories(scanner, updated, secondGame, wallpaper, epicGame);

                registryUnavailable = false;
                File.WriteAllText(folders, "\"LibraryFolders\" { }");
                File.Delete(first);
                File.Delete(epicManifest);
                scanner.Scan();
                CheckDirectories(scanner);
                Check(scanner.DefaultAllowedDirectories.Length == 0, "Removed library drops its defaults.");
            }
            finally { Directory.Delete(sandbox, true); }
        }

        private static void TestAdditionalSources()
        {
            string fixture = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            string branch = @"Software\DesktopShortcutRemap.Tests\" + Guid.NewGuid().ToString("N");
            Directory.CreateDirectory(fixture);
            try
            {
                var sources = new List<InstalledGameSource>();
                string gog = Directory.CreateDirectory(Path.Combine(fixture, "Example G")).FullName;
                string ubi = Directory.CreateDirectory(Path.Combine(fixture, "Example U")).FullName;
                string content = Directory.CreateDirectory(Path.Combine(fixture, @"Custom Library\Example X\Content")).FullName;
                Directory.CreateDirectory(Path.Combine(fixture, @"Custom Library\Unrelated"));
                File.WriteAllText(Path.Combine(content, "MicrosoftGame.config"), "<Game/>");
                using (var marker = new BinaryWriter(File.Create(Path.Combine(fixture, ".GamingRoot"))))
                {
                    marker.Write(0x58424752);
                    marker.Write(1);
                    marker.Write(Encoding.Unicode.GetBytes("Custom Library\0"));
                }
                using (var test = Registry.CurrentUser.CreateSubKey(branch))
                {
                    foreach (string field in new[] { "path", "InstallDir" })
                    {
                        string directory = field == "path" ? gog : ubi;
                        using (var catalog = test.CreateSubKey(field))
                        {
                            using (var game = catalog.CreateSubKey("123")) game.SetValue(field, directory);
                            using (var invalid = catalog.CreateSubKey("not-an-id")) invalid.SetValue(field, fixture);
                            using (var stale = catalog.CreateSubKey("999")) stale.SetValue(field, Path.Combine(fixture, "missing"));
                        }
                        sources.Add(new InstalledGameSource(field, delegate
                        {
                            using (var catalog = test.OpenSubKey(field))
                                return new List<string>(InstalledGameSource.ReadCatalog(catalog, field));
                        }));
                    }
                    sources.Add(new InstalledGameSource("Xbox", () => InstalledGameSource.XboxDrive(fixture)));
                    var scanner = new GameLibrary(() => new string[0], Path.Combine(fixture, "no-epic"), sources.ToArray());
                    scanner.Scan();
                    CheckDirectories(scanner, gog, ubi, content);
                    File.WriteAllText(Path.Combine(fixture, ".GamingRoot"), "invalid");
                    test.DeleteSubKeyTree("path");
                    scanner.Scan();
                    CheckDirectories(scanner, ubi, content);
                    File.Delete(Path.Combine(fixture, ".GamingRoot"));
                    test.DeleteSubKeyTree("InstallDir");
                    scanner.Scan();
                    CheckDirectories(scanner);
                }
                string old = Directory.CreateDirectory(Path.Combine(fixture, "old")).FullName;
                string current = Path.Combine(fixture, "current");
                File.WriteAllText(Path.Combine(old, "settings.json"), "{\"SideButton\":1}");
                string warning;
                Check(Settings.LoadFrom(current, old, out warning).Mappings[11].From == "Mouse4" && warning == null, "Legacy settings survive rename");
                Directory.CreateDirectory(current);
                File.WriteAllText(Path.Combine(current, "settings.json"), "{\"Mappings\":[]}");
                Check(Settings.LoadFrom(current, old, out warning).Mappings.Length == 0 && warning == null, "Current settings win over legacy");
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(branch, false);
                Directory.Delete(fixture, true);
            }
        }

        private static string Quote(string text)
        {
            return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private static void WriteSteamGame(string manifest, string game)
        {
            File.WriteAllText(manifest, "\"AppState\" { \"installdir\" " + Quote(game) + " }");
        }

        private static void CheckDirectories(GameLibrary scanner, params string[] expected)
        {
            string[] actual = scanner.Directories;
            Array.Sort(expected, StringComparer.OrdinalIgnoreCase);
            Check(actual.Length == expected.Length, "Unexpected directories: " + String.Join("; ", actual));
            for (int i = 0; i < expected.Length; i++)
                Check(String.Equals(actual[i], expected[i], StringComparison.OrdinalIgnoreCase), "Expected " + expected[i] + ", found " + actual[i]);
        }

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
        }
    }
}
