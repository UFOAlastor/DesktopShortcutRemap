using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;

namespace DesktopShortcutRemap
{
    internal sealed class TaskViewSelection
    {
        private const string HostClass = "XamlExplorerHostIslandWindow";
        private static readonly Chord WinTab = Chord.Parse("Win+Tab");
        private static readonly Chord Dismiss = Chord.Parse("Escape");
        private int busy;

        internal static bool IsWinTab(int key, Modifiers modifiers)
        {
            const Modifiers windows = Modifiers.LeftWin | Modifiers.RightWin;
            return key == 9 && (modifiers & windows) != 0 && (modifiers & ~windows) == 0;
        }

        internal static bool IsShellHost(IntPtr window)
        {
            var name = new StringBuilder(128);
            if (window == IntPtr.Zero || GetClassNameW(window, name, name.Capacity) != HostClass.Length
                || name.ToString() != HostClass) return false;
            uint shell, host;
            GetWindowThreadProcessId(GetShellWindow(), out shell);
            GetWindowThreadProcessId(window, out host);
            return shell != 0 && shell == host;
        }

        // The hook captures the pointer when Win+Tab is pressed. All UIA work runs
        // off the hook thread, and only in response to a shortcut confirmation.
        internal void Confirm(IntPtr window, Point point, Func<bool> allowed, Action<Chord> sendShortcut)
        {
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                IntPtr previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
                try
                {
                    if (!allowed() || window != GetForegroundWindow()) return;
                    var root = Timeline(window);
                    if (root == null)
                    {
                        if (allowed() && window == GetForegroundWindow()) sendShortcut(WinTab);
                        return;
                    }
                    var hit = Hit(root, point);
                    object pattern;
                    if (hit == null)
                    {
                        if (allowed() && window == GetForegroundWindow()) sendShortcut(Dismiss);
                    }
                    else if (hit.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)
                        && allowed() && window == GetForegroundWindow()) ((InvokePattern)pattern).Invoke();
                }
                catch (ElementNotAvailableException) { }
                catch (InvalidOperationException) { }
                catch (COMException) { }
                catch (UnauthorizedAccessException) { }
                finally
                {
                    if (previous != IntPtr.Zero) SetThreadDpiAwarenessContext(previous);
                    Interlocked.Exchange(ref busy, 0);
                }
            });
        }

        internal static AutomationElement Timeline(IntPtr window)
        {
            // FromHandle(host) can expose an empty pane even while the focused
            // shell element exposes its complete ancestry through the XAML island.
            AutomationElement root = null, node = AutomationElement.FocusedElement;
            for (int depth = 0; node != null && depth < 24; depth++, node = TreeWalker.RawViewWalker.GetParent(node))
            {
                var current = node.Current;
                if (current.AutomationId == "TaskViewTimelineRoot" && current.ControlType == ControlType.Custom) root = node;
                if (current.NativeWindowHandle != 0 && new IntPtr(current.NativeWindowHandle) == window)
                    return current.ClassName == HostClass ? root : null;
            }
            return null;
        }

        internal static AutomationElement Child(AutomationElement parent, string id, ControlType type)
        {
            var condition = new AndCondition(new PropertyCondition(AutomationElement.AutomationIdProperty, id),
                new PropertyCondition(AutomationElement.ControlTypeProperty, type));
            return parent.FindFirst(TreeScope.Children, condition);
        }

        internal static AutomationElement Hit(AutomationElement root, Point point)
        {
            if (root == null) return null;
            var list = Child(root, "SwitchItemListControl", ControlType.List);
            var desktops = Child(root, "DesktopsListScrollViewer", ControlType.Pane);
            if (list == null || desktops == null || desktops.Current.BoundingRectangle.Contains(point)
                || !list.Current.BoundingRectangle.Contains(point)) return null;

            AutomationElement match = null;
            foreach (AutomationElement item in list.FindAll(TreeScope.Children,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)))
            {
                var current = item.Current;
                if (current.IsOffscreen || !current.IsEnabled || !current.BoundingRectangle.Contains(point)) continue;
                var close = Child(item, "CloseButton", ControlType.Button);
                if (match != null || close == null) return null;
                Rect closeRect = close.Current.BoundingRectangle;
                if (closeRect.IsEmpty || closeRect.Width <= 0 || closeRect.Height <= 0
                    || !current.BoundingRectangle.IntersectsWith(closeRect) || closeRect.Contains(point)) return null;
                match = item;
            }
            return match;
        }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetClassNameW(IntPtr window, StringBuilder buffer, int capacity);
    }
}
