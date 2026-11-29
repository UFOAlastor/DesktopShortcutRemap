using System;

namespace DesktopShortcutRemap
{
    [Flags]
    internal enum Modifiers
    {
        None = 0,
        LeftAlt = 1,
        RightAlt = 2,
        LeftControl = 4,
        RightControl = 8,
        LeftShift = 16,
        RightShift = 32,
        LeftWin = 64,
        RightWin = 128
    }

    internal enum PressKey
    {
        A = 'A', C = 'C', F = 'F', N = 'N', O = 'O', P = 'P', S = 'S',
        V = 'V', X = 'X', Z = 'Z', X1 = 256, X2 = 257, Middle, MouseLeft, MouseRight
    }

    // Hook-thread-only state. The first down decides the disposition of the entire press,
    // independently of any later policy, pause, side button, or focus change.
    internal sealed class RemapStateMachine
    {
        private enum PressState { Idle, Passed, Consumed }
        private static readonly bool[] KeyboardKeys = Chord.SupportedKeyboard();
        private readonly PressState[] presses = new PressState[(int)PressKey.MouseRight + 1];
        private Modifiers physical;

        internal static bool IsKeyboardKey(int vk)
        {
            return (uint)vk < KeyboardKeys.Length && KeyboardKeys[vk];
        }

        internal RemapStateMachine(Modifiers initial, Func<int, bool> isDown)
        {
            physical = initial;
            for (int vk = 0; vk < KeyboardKeys.Length; vk++)
                if (KeyboardKeys[vk] && isDown(vk)) presses[vk] = PressState.Passed;
            if (isDown(1)) presses[(int)PressKey.MouseLeft] = PressState.Passed;
            if (isDown(2)) presses[(int)PressKey.MouseRight] = PressState.Passed;
            if (isDown(4)) presses[(int)PressKey.Middle] = PressState.Passed;
            if (isDown(0x05)) presses[(int)PressKey.X1] = PressState.Passed;
            if (isDown(0x06)) presses[(int)PressKey.X2] = PressState.Passed;
        }

        private ulong modifierVersion;
        private readonly ulong[] lastChange = new ulong[8];

        internal Modifiers Physical { get { return physical; } }

        internal ulong OtherModifierVersion(Modifiers source)
        {
            ulong latest = 0;
            for (int bit = 0; bit < lastChange.Length; bit++)
                if (((int)source & (1 << bit)) == 0 && lastChange[bit] > latest) latest = lastChange[bit];
            return latest;
        }

        internal bool HasConsumedPress
        {
            get
            {
                for (int i = 0; i < presses.Length; i++)
                    if (presses[i] == PressState.Consumed) return true;
                return false;
            }
        }

        internal void ObserveModifier(Modifiers modifier, bool down)
        {
            Modifiers next = down ? physical | modifier : physical & ~modifier;
            Modifiers changed = next ^ physical;
            if (changed == Modifiers.None) return;
            physical = next;
            modifierVersion++;
            for (int bit = 0; bit < lastChange.Length; bit++)
                if ((changed & (Modifiers)(1 << bit)) != 0) lastChange[bit] = modifierVersion;
        }

        internal bool ConfirmPressModifiers(Modifiers logical, bool? eventAltDown)
        {
            Modifiers observed = physical;
            // A release can be missed across desktops. Forget stale bits, but never
            // promote an injected or otherwise unobserved down into a physical press.
            ObserveModifier(observed & ~logical, false);
            bool altHeld = (observed & (Modifiers.LeftAlt | Modifiers.RightAlt)) != 0;
            return observed == logical && (!eventAltDown.HasValue || eventAltDown.Value == altHeld);
        }

        internal bool CanDispatch(Modifiers source, Modifiers logical, ulong originalVersion)
        {
            return ((physical | logical) & ~source) == 0 && OtherModifierVersion(source) == originalVersion;
        }

        internal bool IsFirstDown(PressKey key, bool down)
        {
            return down && presses[(int)key] == PressState.Idle;
        }

        internal bool ObservePress(PressKey key, bool down, bool queued)
        {
            int index = (int)key;
            if (down && presses[index] == PressState.Idle)
                presses[index] = queued ? PressState.Consumed : PressState.Passed;
            bool consume = presses[index] == PressState.Consumed;
            if (!down) presses[index] = PressState.Idle;
            return consume;
        }

        internal static bool InjectedKeyboard(uint flags) { return (flags & 0x12) != 0; }
        internal static bool InjectedMouse(uint flags) { return (flags & 0x03) != 0; }
    }
}
