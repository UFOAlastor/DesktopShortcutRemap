using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Forms;

namespace DesktopShortcutRemap
{
    internal static class TaskViewSmoke
    {
        internal static void Fixture(string name)
        {
            Application.Run(new Form { Text = "Task View fixture " + name });
        }

        private static Process Start(string name)
        {
            return Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--task-view-window " + name)
                { UseShellExecute = false, CreateNoWindow = true });
        }

        internal static void Run()
        {
            SetThreadDpiAwarenessContext(new IntPtr(-4));
            using (var a = Start("A"))
            using (var b = Start("B"))
            try
            {
                WaitForWindow(a, "A");
                WaitForWindow(b, "B");
                var view = OpenView();
                var host = view.Host;
                Point center = Center(view.A);
                Move(center);
                Thread.Sleep(600);
                if (GetForegroundWindow() != host) throw new Exception("Hover alone activated a window.");
                if (!Same(TaskViewSelection.Hit(view.Root, center), view.ItemA)) throw new Exception("Fixture A not identified.");
                // The hosted runner is elevated. Restrict the fixture's authorization
                // to this exact Explorer window and keep the installed input hooks real.
                uint shellPid;
                uint thread = GetWindowThreadProcessId(host, out shellPid);
                var target = new Target(host, shellPid, thread, 0);
                using (var hooks = new InputHooks(() => GetForegroundWindow() == host ? target : null,
                    candidate => candidate == target && GetForegroundWindow() == host))
                {
                    hooks.TaskViewSelectionEnabled = true;
                    hooks.Start();
                    if (hooks.Status != Ui.Get("Running")) throw new Exception("Input hooks unavailable.");
                    var rules = new MappingTable(new[] {
                        new MappingRule { From = "F8", To = "Win+Tab" },
                        new MappingRule { From = "Mouse3", To = "RightWin+Tab" },
                        new MappingRule { From = "Ctrl", To = "Win+Tab" } });
                    Move(Center(view.B));
                    PressWinTab();
                    WaitForActivation(host, b, a);
                    Console.WriteLine("Direct Win+Tab selected the second fixture.");
                    // Establish B as the previous window before testing cancellation.
                    for (int region = 0; region < 3; region++)
                    {
                        view = OpenView();
                        host = view.Host;
                        thread = GetWindowThreadProcessId(host, out shellPid);
                        target = new Target(host, shellPid, thread, 0);
                        Point excluded = region == 0 ? Background(view) :
                            region == 1 ? Center(view.CloseA) : Center(view.Desktops);
                        Move(excluded);
                        if (TaskViewSelection.Hit(view.Root, excluded) != null) throw new Exception("Excluded point classified as a thumbnail.");
                        if (region == 2) SendMapped(hooks, rules.Find(PressKey.Middle, Modifiers.None));
                        else PressWinTab();
                        WaitForActivation(host, b, a);
                    }
                    Console.WriteLine("Background, close button and desktop strip dismissed Task View and restored fixture B.");
                    bool selectA = true;
                    foreach (var output in new[] { rules.Find((PressKey)0x77, Modifiers.None),
                        rules.Find(PressKey.Middle, Modifiers.None), rules.FindTap(Modifiers.LeftControl) })
                    {
                        view = OpenView();
                        host = view.Host;
                        thread = GetWindowThreadProcessId(host, out shellPid);
                        target = new Target(host, shellPid, thread, 0);
                        Move(Center(selectA ? view.A : view.B));
                        SendMapped(hooks, output);
                        WaitForActivation(host, selectA ? a : b, selectA ? b : a);
                        selectA = !selectA;
                    }
                    Console.WriteLine("Keyboard, mouse and modifier-tap outputs each activated the pointed fixture.");
                }
            }
            finally
            {
                if (!a.HasExited) a.Kill();
                if (!b.HasExited) b.Kill();
            }
        }

        private static void SendMapped(InputHooks hooks, Chord output)
        {
            var batch = new InputHooks.ShortcutBatch();
            int length = batch.Build(output.Key, Modifiers.None, Modifiers.None, output.OutputModifiers(Modifiers.None));
            if (hooks.SendBatch(batch, length) != length) throw new Exception("Mapped Win+Tab output failed.");
        }

        private static Point Background(View view)
        {
            Rect bounds = view.Root.Current.BoundingRectangle;
            var list = TaskViewSelection.Child(view.Root, "SwitchItemListControl", ControlType.List);
            var windows = list.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
            for (double y = bounds.Top + 5; y < bounds.Bottom; y += 32)
                for (double x = bounds.Left + 5; x < bounds.Right; x += 32)
                {
                    var point = new Point(x, y);
                    if (view.Desktops.Contains(point)) continue;
                    bool covered = false;
                    foreach (AutomationElement item in windows)
                        if (item.Current.BoundingRectangle.Contains(point)) { covered = true; break; }
                    if (!covered) return point;
                }
            throw new Exception("No Task View background point outside thumbnails and the desktop strip.");
        }

        private static void WaitForActivation(IntPtr host, Process expected, Process other)
        {
            var elapsed = Stopwatch.StartNew();
            var stable = new Stopwatch();
            uint pid;
            bool visible;
            Modifiers modifiers;
            do
            {
                if (expected.HasExited || other.HasExited) throw new Exception("A fixture closed during selection.");
                GetWindowThreadProcessId(GetForegroundWindow(), out pid);
                int cloaked;
                visible = IsWindowVisible(host)
                    && (DwmGetWindowAttribute(host, 14 /* DWMWA_CLOAKED */, out cloaked, sizeof(int)) != 0 || cloaked == 0);
                modifiers = InputHooks.AsyncModifiers();
                if (pid == expected.Id && !visible && modifiers == Modifiers.None)
                {
                    stable.Start();
                    if (stable.ElapsedMilliseconds >= 250) return;
                }
                else stable.Reset();
                Thread.Sleep(40);
            } while (elapsed.ElapsedMilliseconds < 6000);
            throw new Exception("Task View did not finish selecting fixture " + expected.Id
                + ". Foreground PID: " + pid + ", previous host visible: " + visible + ", modifiers: " + modifiers);
        }

        private static void WaitForWindow(Process process, string name)
        {
            string title = "Task View fixture " + name;
            var elapsed = Stopwatch.StartNew();
            while (!process.HasExited && elapsed.ElapsedMilliseconds < 15000)
            {
                IntPtr window = FindWindow(null, title);
                uint pid;
                if (window != IntPtr.Zero && GetWindowThreadProcessId(window, out pid) != 0 && pid == process.Id) return;
                Thread.Sleep(50);
            }
            throw new Exception("Fixture window did not appear: " + name);
        }

        private static bool Same(AutomationElement found, AutomationElement expected)
        { return found != null && Automation.Compare(found, expected); }

        private static AutomationElement FindFixture(AutomationElement list, string name)
        {
            foreach (AutomationElement item in list.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)))
                if (item.Current.Name.Contains("Task View fixture " + name)) return item;
            return null;
        }

        private static Point Center(Rect r)
        {
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) throw new Exception("Missing control bounds.");
            return new Point((int)(r.Left + r.Width / 2), (int)(r.Top + r.Height / 2));
        }

        private static void Move(Point p)
        { if (!SetPhysicalCursorPos((int)p.X, (int)p.Y)) throw new Exception("Cannot move test cursor."); }

        private sealed class View
        {
            internal IntPtr Host;
            internal AutomationElement Root, ItemA;
            internal Rect A, B, CloseA, Desktops;

            internal bool SameLayout(View other)
            {
                return other != null && Host == other.Host && A == other.A && B == other.B
                    && CloseA == other.CloseA && Desktops == other.Desktops;
            }
        }

        private static bool HasArea(Rect r) { return r.Width > 0 && r.Height > 0; }

        private static View ReadView(out string stage)
        {
            stage = "Explorer foreground";
            var host = GetForegroundWindow();
            if (!TaskViewSelection.IsShellHost(host)) return null;
            stage = "Task View tree";
            var root = TaskViewSelection.Timeline(host);
            if (root == null) return null;
            stage = "window and desktop lists";
            var list = TaskViewSelection.Child(root, "SwitchItemListControl", ControlType.List);
            var desktops = TaskViewSelection.Child(root, "DesktopsListScrollViewer", ControlType.Pane);
            if (list == null || desktops == null) return null;
            stage = "both fixture thumbnails";
            var a = FindFixture(list, "A");
            var b = FindFixture(list, "B");
            if (a == null || b == null || a.Current.IsOffscreen || b.Current.IsOffscreen) return null;
            stage = "thumbnail and control bounds";
            var close = TaskViewSelection.Child(a, "CloseButton", ControlType.Button);
            if (close == null) return null;
            var view = new View { Host = host, Root = root, ItemA = a, A = a.Current.BoundingRectangle,
                B = b.Current.BoundingRectangle, CloseA = close.Current.BoundingRectangle,
                Desktops = desktops.Current.BoundingRectangle };
            if (!HasArea(view.A) || !HasArea(view.B) || !HasArea(view.CloseA) || !HasArea(view.Desktops)
                || !view.A.IntersectsWith(view.CloseA) || host != GetForegroundWindow()) return null;
            stage = "stable thumbnail and control bounds";
            return view;
        }

        private static View OpenView()
        {
            PressWinTab();
            var elapsed = Stopwatch.StartNew();
            View previous = null;
            string stage;
            do
            {
                View current = null;
                try { current = ReadView(out stage); }
                catch (ElementNotAvailableException) { stage = "Explorer replaced a UI Automation element"; }
                if (current != null && current.SameLayout(previous)) return current;
                previous = current;
                Thread.Sleep(80);
            } while (elapsed.ElapsedMilliseconds < 6000);
            throw new Exception("Task View did not become ready. Waiting for " + stage
                + ", modifiers: " + InputHooks.AsyncModifiers());
        }

        private static void PressWinTab()
        {
            keybd_event(0x5B, 0x5B, 1, UIntPtr.Zero); keybd_event(9, 15, 0, UIntPtr.Zero);
            keybd_event(9, 15, 2, UIntPtr.Zero); keybd_event(0x5B, 0x5B, 3, UIntPtr.Zero);
        }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern bool SetPhysicalCursorPos(int x, int y);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    }
}
