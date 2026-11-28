using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace DesktopGameRemap
{
    internal static class InputTests
    {
        public static void Run()
        {
            HeldPressesKeepTheirDisposition();
            KeyboardShortcutsPairIndependently();
            SideButtonsPairIndependently();
            ModifierRulesAndQueuedWork();
            InjectedFlagsAndNativeLayout();
        }

        private static void HeldPressesKeepTheirDisposition()
        {
            var state = new RemapStateMachine(Modifiers.None, vk => vk == 'A');
            Require(!state.IsFirstDown(PressKey.A, true), "an A held at startup is already passed");
            Require(!state.ObservePress(PressKey.A, true, true), "a passed A repeat remains passed");
            Require(!state.ObservePress(PressKey.A, false, true), "a passed A up remains passed");
            Require(state.IsFirstDown(PressKey.A, true), "A up resets the press");
            Require(state.ObservePress(PressKey.A, true, true), "a queued A down is consumed");
            Require(!state.IsFirstDown(PressKey.A, true), "no queuing for A repeat");
            Require(state.ObservePress(PressKey.A, true, false), "a consumed repeat stays consumed after pause or focus change");
            Require(state.ObservePress(PressKey.A, false, false), "a consumed up stays consumed after pause or focus change");
            Require(!state.ObservePress(PressKey.A, false, false), "an unmatched up passes");
            Require(!state.ObservePress(PressKey.A, true, false), "a queue rejection passes the initial down");
            Require(!state.ObservePress(PressKey.A, true, true), "queue recovery cannot consume an already passed press");
        }

        private static void KeyboardShortcutsPairIndependently()
        {
            const string expected = "AXCVZFSPNO";
            for (int vk = 0; vk < 256; vk++)
                Require(RemapStateMachine.IsKeyboardKey(vk) == (expected.IndexOf((char)vk) >= 0),
                    "exact set of supported keys: " + vk);
            var state = new RemapStateMachine(Modifiers.LeftAlt, vk => vk == 'C');
            Require(!state.IsFirstDown(PressKey.C, true), "C held at startup is already passed");
            Require(state.ObservePress(PressKey.V, true, true), "queued V is consumed while C stays passed");
            Require(!state.ObservePress(PressKey.C, false, false), "C release passes independently");
            Require(state.ObservePress(PressKey.V, false, false), "consumed V release remains paired");
        }

        private static void SideButtonsPairIndependently()
        {
            var state = new RemapStateMachine(Modifiers.None, vk => false);
            Require(state.ObservePress(PressKey.X2, true, true), "mapped X2 down");
            Require(!state.ObservePress(PressKey.X1, true, false), "unmapped X1 down");
            Require(state.ObservePress(PressKey.X2, false, false), "X2 up remains paired after changing side button");
            Require(!state.ObservePress(PressKey.X1, true, true), "X1 repeat remains passed after changing side button");
            Require(!state.ObservePress(PressKey.X1, false, false), "X1 up passes independently");
            Require(state.ObservePress(PressKey.X1, true, true), "a new X1 press is now eligible");
        }

        private static void ModifierRulesAndQueuedWork()
        {
            var state = new RemapStateMachine(Modifiers.None, vk => false);
            Require(!state.CanMapKeyboard(Modifiers.None), "bare A passes");
            Require(state.CanMapSide(Modifiers.None), "unmodified side button can map");
            ulong sideVersion = state.ModifierVersionFor(PressKey.X1);
            state.ObserveModifier(Modifiers.LeftAlt, true);
            Require(state.CanMapKeyboard(Modifiers.LeftAlt), "lone left Alt qualifies");
            Require(state.CanMapKeyboard(Modifiers.None), "fast Alt+letter qualifies before async Alt catches up");
            Require(!state.CanMapKeyboard(Modifiers.LeftAlt | Modifiers.LeftControl), "OS-only Ctrl blocks mapping");
            Require(!state.CanMapSide(Modifiers.None), "physically modified side button passes");
            ulong version = state.ModifierVersionFor(PressKey.C);
            state.ObserveModifier(Modifiers.LeftAlt, true);
            foreach (char vk in "AXCVZFSPNO")
                Require(state.CanDispatch((PressKey)vk, Modifiers.LeftAlt, version), "eligible keyboard shortcut: " + vk);
            Require(!state.CanDispatch(PressKey.C, Modifiers.LeftAlt | Modifiers.RightControl, version), "logical Ctrl cancels work");
            state.ObserveModifier(Modifiers.LeftAlt, false);
            Require(state.CanDispatch(PressKey.C, Modifiers.LeftAlt, version), "a fast Alt release preceding the async update still dispatches");
            Require(state.CanDispatch(PressKey.X, Modifiers.None, version), "a fast Alt release before dispatch still sends the shortcut");
            Require(!state.CanDispatch(PressKey.X1, Modifiers.None, sideVersion), "Alt transitions still cancel queued mouse shortcuts");
            Require(!state.CanMapKeyboard(Modifiers.LeftAlt), "stale async Alt cannot turn a bare letter into a shortcut");
            state.ObserveModifier(Modifiers.LeftAlt, true);
            state.ObserveModifier(Modifiers.LeftShift, true);
            Require(!state.CanMapKeyboard(Modifiers.LeftAlt | Modifiers.LeftShift), "Shift+Alt passes");
            state.ObserveModifier(Modifiers.LeftShift, false);
            Require(!state.CanDispatch(PressKey.V, Modifiers.LeftAlt, version), "other modifier release and return still cancels work");
            state.ObserveModifier(Modifiers.LeftAlt, false);
            state.ObserveModifier(Modifiers.RightAlt, true);
            Require(!state.CanMapKeyboard(Modifiers.RightAlt | Modifiers.LeftControl), "AltGr passes");
            Require(!state.CanMapKeyboard(Modifiers.RightAlt), "ordinary right Alt also passes");
        }

        private static void InjectedFlagsAndNativeLayout()
        {
            Require(RemapStateMachine.InjectedKeyboard(0x10) && RemapStateMachine.InjectedKeyboard(0x02)
                && !RemapStateMachine.InjectedKeyboard(0xA1), "keyboard injected flags are independent of extended, Alt and up flags");
            Require(RemapStateMachine.InjectedMouse(1) && RemapStateMachine.InjectedMouse(2)
                && !RemapStateMachine.InjectedMouse(0), "mouse injected flags");
            Type hook = typeof(InputHooks);
            Type input = hook.GetNestedType("NativeInput", BindingFlags.NonPublic);
            Type keyboard = hook.GetNestedType("KeyInput", BindingFlags.NonPublic);
            Type message = hook.GetNestedType("NativeMessage", BindingFlags.NonPublic);
            Require(IntPtr.Size == 8 && Marshal.SizeOf(input) == 40 && Marshal.OffsetOf(input, "payload").ToInt32() == 8
                && Marshal.SizeOf(keyboard) == 24 && Marshal.OffsetOf(keyboard, "extraInfo").ToInt32() == 16
                && Marshal.SizeOf(message) == 48, "x64 native layout");
        }

        private static void Require(bool condition, string test)
        {
            if (!condition) throw new InvalidOperationException("Input test: " + test);
        }
    }
}
