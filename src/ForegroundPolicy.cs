using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace DesktopShortcutRemap
{
    // A reference identifies one published foreground authorization, not just a process.
    public sealed class Target
    {
        internal Target(IntPtr window, uint processId, uint threadId, long generation)
        {
            Window = window;
            ProcessId = processId;
            ThreadId = threadId;
            Generation = generation;
        }

        public IntPtr Window { get; private set; }
        public uint ProcessId { get; private set; }
        internal uint ThreadId { get; private set; }
        internal long Generation { get; private set; }
    }

    internal sealed class GameSettingsSnapshot
    {
        internal GameSettingsSnapshot(string[] detectedDirectories, string[] disabledAutoDirectories, string[] defaultAllowed, string status)
        {
            DetectedDirectories = (string[])detectedDirectories.Clone();
            DisabledAutoDirectories = (string[])disabledAutoDirectories.Clone();
            DefaultAllowedDirectories = (string[])defaultAllowed.Clone();
            Status = status;
        }

        internal string[] DetectedDirectories { get; private set; }
        internal string[] DisabledAutoDirectories { get; private set; }
        internal string[] DefaultAllowedDirectories { get; private set; }
        internal string Status { get; private set; }
    }

    public sealed class ForegroundPolicy : IDisposable
    {
        private const int PollMilliseconds = 50;
        private const int ScanIntervalMilliseconds = 5 * 60 * 1000;
        private const int HighIntegrity = 0x3000;
        private volatile int ownIntegrity = -2; // -2: pending, -1: unreadable or elevated.
        private readonly object changes = new object();
        private volatile bool disposed;
        private bool scanRequested = true;
        private string scanStatus = Ui.Get("Unscanned");
        private string[] defaultAllowed = new string[0], userAllowed = new string[0], forcedExclusions = new string[0];
        private volatile Rules rules = new Rules(0, false, new string[0], new string[0], new PolicyPaths.Exclusion[0]);
        private volatile Target allowed;

        public ForegroundPolicy() : this(new GameLibrary()) { }

        internal ForegroundPolicy(GameLibrary library)
        {
            new Thread(PollForeground) { IsBackground = true, Name = "Foreground policy" }.Start();
            new Thread(new ThreadStart(delegate { ScanLibraries(library); })) { IsBackground = true, Name = "Game library scan" }.Start();
        }

        public void UpdateExclusions(string[] exclusions, string[] disabledAutoDirectories)
        {
            UpdateExclusions(exclusions, disabledAutoDirectories, null);
        }

        public void UpdateExclusions(string[] exclusions, string[] disabledAutoDirectories, string[] forcedAutoExclusions)
        {
            PolicyPaths.Exclusion[] updated = PolicyPaths.Exclusions(exclusions);
            lock (changes)
            {
                if (disposed) return;
                userAllowed = PolicyPaths.NormalizeDirectories(disabledAutoDirectories);
                forcedExclusions = PolicyPaths.NormalizeDirectories(forcedAutoExclusions);
                PublishRules(rules.ScanCompleted, rules.DetectedDirectories, updated);
            }
        }

        private void PublishRules(bool scanned, string[] detected, PolicyPaths.Exclusion[] manual)
        {
            var allowedDirs = new HashSet<string>(defaultAllowed, StringComparer.OrdinalIgnoreCase);
            allowedDirs.UnionWith(userAllowed);
            allowedDirs.ExceptWith(forcedExclusions);
            rules = new Rules(rules.Generation + 1, scanned, detected, new List<string>(allowedDirs).ToArray(), manual);
        }

        public void Refresh()
        {
            lock (changes)
            {
                if (disposed) return;
                scanRequested = true;
                Monitor.Pulse(changes);
            }
        }

        internal GameSettingsSnapshot GetGameSettingsSnapshot()
        {
            lock (changes)
                return new GameSettingsSnapshot(rules.DetectedDirectories, rules.DisabledAutoDirectories,
                    defaultAllowed, StatusWithIntegrityWarning(scanStatus));
        }

        private string StatusWithIntegrityWarning(string status)
        {
            if (ownIntegrity != -1) return status;
            return Ui.Get("IntegrityWarning")
                + Environment.NewLine + Environment.NewLine + status;
        }

        public string Report
        {
            get
            {
                Rules snapshot;
                string status;
                lock (changes) { snapshot = rules; status = scanStatus; }
                var text = new StringBuilder();
                text.Append(StatusWithIntegrityWarning(status)).AppendLine().AppendLine().AppendLine(Ui.Get("GameDirectories"));
                if (snapshot.DetectedDirectories.Length == 0) text.AppendLine(Ui.Get("None"));
                var disabled = new HashSet<string>(snapshot.DisabledAutoDirectories, StringComparer.OrdinalIgnoreCase);
                foreach (string directory in snapshot.DetectedDirectories)
                    text.AppendLine(disabled.Contains(directory) ? directory + Ui.Get("AutoDisabled") : directory);
                text.AppendLine().AppendLine(Ui.Get("ManualHeading"));
                if (snapshot.Exclusions.Length == 0) text.AppendLine(Ui.Get("None"));
                foreach (PolicyPaths.Exclusion entry in snapshot.Exclusions)
                    text.AppendLine(entry.Path + (entry.FileOnly ? Ui.Get("ExeSuffix") : Ui.Get("FolderSuffix")));
                return text.ToString();
            }
        }

        public Target ReadAllowed()
        {
            Target target = allowed;
            return StillAllowed(target) ? target : null;
        }

        public bool StillAllowed(Target target)
        {
            // Hook path: no locks, waits, file access, process handles, or allocations.
            Rules current = rules;
            if (target == null || disposed || !current.ScanCompleted || !ReferenceEquals(target, allowed) || target.Generation != current.Generation)
                return false;
            if (!MatchesForeground(target.Window, target.ProcessId, target.ThreadId)) return false;
            return ReferenceEquals(current, rules) && ReferenceEquals(target, allowed) && !disposed;
        }

        public void Dispose()
        {
            lock (changes)
            {
                disposed = true;
                allowed = null;
                Monitor.Pulse(changes);
            }
        }

        private void ScanLibraries(GameLibrary library)
        {
            while (!disposed)
            {
                lock (changes)
                {
                    if (!disposed && !scanRequested) Monitor.Wait(changes, ScanIntervalMilliseconds);
                    if (disposed) return;
                    scanRequested = false;
                }
                try
                {
                    library.Scan();
                    string[] directories = library.Directories;
                    string[] defaults = library.DefaultAllowedDirectories;
                    lock (changes)
                    {
                        if (disposed) return;
                        if (!rules.ScanCompleted || !SameDirectories(directories, rules.DetectedDirectories) || !SameDirectories(defaults, defaultAllowed))
                        {
                            defaultAllowed = defaults;
                            PublishRules(true, directories, rules.Exclusions);
                        }
                        scanStatus = library.Status;
                    }
                }
                catch (Exception e)
                {
                    lock (changes)
                    {
                        if (disposed) return;
                        if (!rules.ScanCompleted)
                            rules = new Rules(rules.Generation + 1, true, rules.DetectedDirectories, rules.DisabledAutoDirectories, rules.Exclusions);
                        scanStatus = Ui.Format("ScanError", e.Message);
                    }
                }
            }
        }

        private static bool SameDirectories(string[] left, string[] right)
        {
            if (left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++)
                if (!String.Equals(left[i], right[i], StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private void PollForeground()
        {
            try
            {
                int integrity = ProcessIntegrity(GetCurrentProcess());
                ownIntegrity = integrity < HighIntegrity ? integrity : -1;
            }
            catch (Exception) { ownIntegrity = -1; }
            if (ownIntegrity < 0) return;

            uint ownProcess = GetCurrentProcessId();
            var pathBuffer = new StringBuilder(32768);
            // Cache both decisions briefly for a stable HWND/PID/TID, never across a seen switch.
            IntPtr lastWindow = IntPtr.Zero;
            uint lastProcess = 0, lastThread = 0;
            Rules lastRules = null;
            int lastCheck = 0;
            while (!disposed)
            {
                try
                {
                    Rules current = rules;
                    if (!current.ScanCompleted)
                    {
                        Thread.Sleep(PollMilliseconds);
                        continue;
                    }
                    IntPtr window = GetForegroundWindow();
                    uint process = 0;
                    uint thread = window == IntPtr.Zero ? 0 : GetWindowThreadProcessId(window, out process);
                    int now = Environment.TickCount;
                    bool same = window == lastWindow && process == lastProcess && thread == lastThread && ReferenceEquals(lastRules, current);
                    if (!same) allowed = null;
                    if (!same || unchecked((uint)(now - lastCheck)) >= 500)
                    {
                        lastWindow = window;
                        lastProcess = process;
                        lastThread = thread;
                        lastRules = current;
                        lastCheck = now;
                        string executable = process == 0 || process == ownProcess || thread == 0 ? null : EligibleExecutable(process, ownIntegrity, pathBuffer);
                        if (executable != null && !PolicyPaths.IsExcluded(executable, current.EffectiveDirectories.Value, current.Exclusions)
                            && MatchesForeground(window, process, thread) && ReferenceEquals(current, rules) && !disposed)
                        {
                            if (allowed == null) allowed = new Target(window, process, thread, current.Generation);
                        }
                        else
                        {
                            allowed = null;
                            // If focus moved during classification, retry even if it moves back before the next poll.
                            if (!MatchesForeground(window, process, thread)) lastRules = null;
                        }
                    }
                }
                catch (Exception)
                {
                    allowed = null;
                    lastRules = null;
                }
                Thread.Sleep(PollMilliseconds);
            }
            allowed = null;
        }

        private static bool MatchesForeground(IntPtr window, uint process, uint thread)
        {
            if (window == IntPtr.Zero || GetForegroundWindow() != window) return false;
            uint actualProcess;
            return GetWindowThreadProcessId(window, out actualProcess) == thread && actualProcess == process
                && GetForegroundWindow() == window;
        }

        private static string EligibleExecutable(uint processId, int ownIntegrity, StringBuilder buffer)
        {
            IntPtr process = OpenProcess(0x1000, false, processId); // PROCESS_QUERY_LIMITED_INFORMATION
            if (process == IntPtr.Zero) return null;
            try
            {
                int integrity = ProcessIntegrity(process);
                if (integrity < 0 || integrity >= HighIntegrity || integrity > ownIntegrity) return null;
                buffer.Length = 0;
                int length = buffer.Capacity;
                return QueryFullProcessImageName(process, 0, buffer, ref length) ? PolicyPaths.Normalize(buffer.ToString()) : null;
            }
            finally { CloseHandle(process); }
        }

        private static int ProcessIntegrity(IntPtr process)
        {
            const int TokenElevation = 20;
            const int TokenIntegrityLevel = 25;
            IntPtr token;
            if (!OpenProcessToken(process, 0x0008, out token)) return -1; // TOKEN_QUERY
            try
            {
                int elevation, size;
                if (!GetTokenElevation(token, TokenElevation, out elevation, sizeof(int), out size) || elevation != 0) return -1;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
                if (size < IntPtr.Size || size > 1024) return -1;
                IntPtr info = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(token, TokenIntegrityLevel, info, size, out size)) return -1;
                    IntPtr sid = Marshal.ReadIntPtr(info); // TOKEN_MANDATORY_LABEL.Label.Sid
                    if (sid == IntPtr.Zero || !IsValidSid(sid)) return -1;
                    int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                    return count > 0 ? Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1))) : -1;
                }
                finally { Marshal.FreeHGlobal(info); }
            }
            finally { CloseHandle(token); }
        }

        private sealed class Rules
        {
            internal readonly long Generation;
            internal readonly bool ScanCompleted;
            internal readonly string[] DetectedDirectories;
            internal readonly string[] DisabledAutoDirectories;
            internal readonly Lazy<string[]> EffectiveDirectories;
            internal readonly PolicyPaths.Exclusion[] Exclusions;

            internal Rules(long generation, bool scanCompleted, string[] detected, string[] disabled, PolicyPaths.Exclusion[] exclusions)
            {
                Generation = generation;
                ScanCompleted = scanCompleted;
                DetectedDirectories = detected;
                DisabledAutoDirectories = disabled;
                Exclusions = exclusions;
                // Only the foreground worker evaluates this, once per rules generation.
                EffectiveDirectories = new Lazy<string[]>(() => PolicyPaths.EffectiveAutoDirectories(detected, disabled),
                    LazyThreadSafetyMode.None);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentProcessId();
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int length);
        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")]
        private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information, int length, out int requiredLength);
        [DllImport("advapi32.dll", EntryPoint = "GetTokenInformation")]
        private static extern bool GetTokenElevation(IntPtr token, int informationClass, out int information, int length, out int requiredLength);
        [DllImport("advapi32.dll")]
        private static extern bool IsValidSid(IntPtr sid);
        [DllImport("advapi32.dll")]
        private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
        [DllImport("advapi32.dll")]
        private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    }

    internal static class PolicyPaths
    {
        internal sealed class Exclusion
        {
            internal readonly string Path;
            internal readonly bool FileOnly;
            internal Exclusion(string path, bool fileOnly) { Path = path; FileOnly = fileOnly; }
        }

        internal static string Normalize(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            path = path.Replace('/', '\\');
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path.Substring(8);
            else if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) path = path.Substring(4);
            if (path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal)) return null;
            bool drive = path.Length >= 3 && ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z'))
                && path[1] == ':' && path[2] == '\\';
            if (!drive && !path.StartsWith(@"\\", StringComparison.Ordinal)) return null;
            if (path.IndexOf(':', drive ? 2 : 0) >= 0 || path.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0) return null;
            try
            {
                string full = Path.GetFullPath(path);
                string root = Path.GetPathRoot(full);
                while (full.Length > root.Length && full[full.Length - 1] == '\\') full = full.Substring(0, full.Length - 1);
                return full;
            }
            catch (ArgumentException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (PathTooLongException) { return null; }
            catch (System.Security.SecurityException) { return null; }
        }

        internal static bool IsDescendant(string path, string directory)
        {
            return path.Length > directory.Length && path.StartsWith(directory, StringComparison.OrdinalIgnoreCase)
                && (directory[directory.Length - 1] == '\\' || path[directory.Length] == '\\');
        }

        internal static string[] NormalizeDirectories(string[] paths)
        {
            var directories = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (paths != null)
            {
                foreach (string raw in paths)
                {
                    string path = Normalize(raw);
                    if (path != null && seen.Add(path)) directories.Add(path);
                }
            }
            return directories.ToArray();
        }

        internal static string[] EffectiveAutoDirectories(string[] detected, string[] disabled)
        {
            // Both arrays are normalized and owned by the published rules.
            if (disabled.Length == 0 || detected.Length == 0) return detected;
            var optOuts = new HashSet<string>(disabled, StringComparer.OrdinalIgnoreCase);
            return Array.FindAll(detected, directory => !optOuts.Contains(directory));
        }

        internal static Exclusion[] Exclusions(string[] paths)
        {
            var entries = new List<Exclusion>();
            if (paths != null)
            {
                foreach (string raw in paths)
                {
                    string path = Normalize(raw);
                    if (path == null) continue;
                    char last = raw[raw.Length - 1];
                    bool file = last != '\\' && last != '/' && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                    entries.Add(new Exclusion(path, file));
                }
            }
            return entries.ToArray();
        }

        internal static bool IsExcluded(string executable, string[] directories, Exclusion[] manual)
        {
            foreach (Exclusion entry in manual)
            {
                if (entry.FileOnly ? String.Equals(executable, entry.Path, StringComparison.OrdinalIgnoreCase) : IsDescendant(executable, entry.Path))
                    return true;
            }
            foreach (string directory in directories)
                if (IsDescendant(executable, directory)) return true;
            return false;
        }
    }
}
