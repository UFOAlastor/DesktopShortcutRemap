using System;

namespace DesktopGameRemap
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
        V = 'V', X = 'X', Z = 'Z', X1 = 256, X2 = 257
    }

    // Hook-thread-only state. The first down decides the disposition of the entire press,
    // independently of any later policy, pause, side button, or focus change.
    internal sealed class RemapStateMachine
    {
        private enum PressState { Idle, Passed, Consumed }
        private static readonly bool[] KeyboardKeys = BuildKeyboardKeys();
        private readonly PressState[] presses = new PressState[(int)PressKey.X2 + 1];
        private Modifiers physical;

        private static bool[] BuildKeyboardKeys()
        {
            var keys = new bool[256];
            foreach (PressKey key in Enum.GetValues(typeof(PressKey)))
                if ((int)key < keys.Length) keys[(int)key] = true;
            return keys;
        }

        internal static bool IsKeyboardKey(int vk)
        {
            return (uint)vk < KeyboardKeys.Length && KeyboardKeys[vk];
        }

        internal RemapStateMachine(Modifiers initial, Func<int, bool> isDown)
        {
            physical = initial;
            for (int vk = 0; vk < KeyboardKeys.Length; vk++)
                if (KeyboardKeys[vk] && isDown(vk)) presses[vk] = PressState.Passed;
            if (isDown(0x05)) presses[(int)PressKey.X1] = PressState.Passed;
            if (isDown(0x06)) presses[(int)PressKey.X2] = PressState.Passed;
        }

        private ulong modifierVersion, otherModifierVersion;

        internal ulong ModifierVersionFor(PressKey key)
        {
            return IsKeyboardKey((int)key) ? otherModifierVersion : modifierVersion;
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

        internal bool IsHeld(Modifiers modifier) { return (physical & modifier) != 0; }

        internal void ObserveModifier(Modifiers modifier, bool down)
        {
            Modifiers next = down ? physical | modifier : physical & ~modifier;
            if (next == physical) return;
            physical = next;
            unchecked
            {
                modifierVersion++;
                if (modifier != Modifiers.LeftAlt) otherModifierVersion++;
            }
        }

        internal bool CanMapKeyboard(Modifiers logical)
        {
            // The hook has already seen physical Alt; Win32's asynchronous state can lag it.
            return physical == Modifiers.LeftAlt && (logical & ~Modifiers.LeftAlt) == 0;
        }

        internal bool CanMapSide(Modifiers logical)
        {
            // Do not change unrelated modifiers or generate a different Windows shortcut.
            return (physical | logical) == Modifiers.None;
        }

        internal bool CanDispatch(PressKey key, Modifiers logical, ulong originalVersion)
        {
            if (ModifierVersionFor(key) != originalVersion) return false;
            // The chord qualified on letter-down. A subsequent left Alt release is not a cancellation.
            return IsKeyboardKey((int)key) ? ((physical | logical) & ~Modifiers.LeftAlt) == 0 : CanMapSide(logical);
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
