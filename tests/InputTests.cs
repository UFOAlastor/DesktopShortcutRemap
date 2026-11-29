using System;
using System.Reflection;
using System.IO;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;

namespace DesktopShortcutRemap
{
    internal static class InputTests
    {
        public static void Run()
        {
            HeldPressesKeepTheirDisposition();
            KeyboardShortcutsPairIndependently();
            SideButtonsPairIndependently();
            ModifierRulesAndQueuedWork();
            MissedAltReleasePassesOrdinaryKeys();
            ConsecutiveAltShortcuts();
            ModifierTaps();
            Require(TaskViewSelection.IsWinTab(9, Modifiers.LeftWin) && TaskViewSelection.IsWinTab(9, Modifiers.RightWin),
                "Either Windows key can confirm a selection");
            Require(!TaskViewSelection.IsWinTab(9, Modifiers.None)
                && !TaskViewSelection.IsWinTab(9, Modifiers.LeftWin | Modifiers.LeftShift)
                && !TaskViewSelection.IsWinTab(65, Modifiers.LeftWin), "Other shortcuts pass through");
            MappingPersistence();
            ShortcutBatches();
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
            var defaults = new MappingTable(MappingRule.Defaults(2));
            for (int vk = 0; vk < 256; vk++)
            {
                var output = defaults.Find((PressKey)vk, Modifiers.LeftAlt);
                Require((output != null) == ("AXCVZFSPNOB".IndexOf((char)vk) >= 0), "default keys: " + vk);
                if (output != null) Require(output.Key == vk && output.OutputModifiers(Modifiers.LeftAlt) == Modifiers.LeftControl, "default target");
            }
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
            var rules = new MappingTable(MappingRule.Defaults(2));
            Require(rules.Find(PressKey.A, state.Physical) == null, "bare A passes");
            Require(rules.Find(PressKey.X2, state.Physical).Key == 9, "unmodified side button maps to Tab");
            ulong sideVersion = state.OtherModifierVersion(Modifiers.None);
            state.ObserveModifier(Modifiers.LeftAlt, true);
            ulong version = state.OtherModifierVersion(Modifiers.LeftAlt);
            Require(rules.Find(PressKey.C, state.Physical) != null, "physical left Alt qualifies");
            Require(!state.CanDispatch(Modifiers.LeftAlt, Modifiers.LeftControl, version), "logical Ctrl blocks work");
            state.ObserveModifier(Modifiers.LeftAlt, false);
            Require(state.CanDispatch(Modifiers.LeftAlt, Modifiers.None, version), "fast Alt release still dispatches");
            Require(!state.CanDispatch(Modifiers.None, Modifiers.None, sideVersion), "extra modifier transitions cancel mouse work");
            state.ObserveModifier(Modifiers.LeftShift, true);
            state.ObserveModifier(Modifiers.LeftShift, false);
            Require(!state.CanDispatch(Modifiers.LeftAlt, Modifiers.None, version), "transient unrelated modifier cancels work");
            Require(rules.Find(PressKey.C, Modifiers.LeftControl | Modifiers.RightAlt) == null, "AltGr passes by default");
        }

        private static void MissedAltReleasePassesOrdinaryKeys()
        {
            var rules = new MappingTable(MappingRule.Defaults(2));
            foreach (char key in "AXCVZFSPNOB")
            {
                var state = new RemapStateMachine(Modifiers.None, vk => false);
                state.ObserveModifier(Modifiers.LeftAlt, true);
                Require(state.ConfirmPressModifiers(Modifiers.LeftAlt, true), "held left Alt qualifies");
                Require(!state.ConfirmPressModifiers(Modifiers.LeftAlt, false), "plain keyboard event vetoes stale Alt");
                Require(!state.ConfirmPressModifiers(Modifiers.None, false), "missed Alt up passes the next key");
                Require(rules.Find((PressKey)key, state.Physical) == null, "plain typing stays unmapped");
                Require(!state.ConfirmPressModifiers(Modifiers.LeftAlt, true), "logical Alt alone cannot start a chord");
                state.ObserveModifier(Modifiers.RightAlt, true);
                Require(state.ConfirmPressModifiers(Modifiers.RightAlt, true)
                    && rules.Find((PressKey)key, state.Physical) == null, "right Alt does not trigger left Alt rules");
                Require(!state.ConfirmPressModifiers(Modifiers.None, null), "mouse press clears a missed release");
                Require(state.ConfirmPressModifiers(Modifiers.None, null), "next bare mouse press qualifies");
            }
        }

        private static void ConsecutiveAltShortcuts()
        {
            var state = new RemapStateMachine(Modifiers.None, vk => false);
            var rules = new MappingTable(MappingRule.Defaults(2));
            var alt = Modifiers.LeftAlt;
            state.ObserveHookModifier(alt, true, 100);
            Require(state.ConfirmPressModifiers(alt, true), "first Alt+A before raw input is delivered");
            state.ObserveDeviceAlt(alt, true, 100);
            foreach (var key in new[] { PressKey.A, PressKey.X, PressKey.N })
            {
                Require(state.IsFirstDown(key, true) && state.ConfirmPressModifiers(Modifiers.None, false),
                    "a device-held Alt survives a logical Alt lift on " + key);
                var output = rules.Find(key, state.Physical);
                Require(output.Key == (int)key && output.OutputModifiers(state.HeldForOutput(Modifiers.None)) == Modifiers.LeftControl,
                    "one Ctrl shortcut on " + key);
                Require(state.ObservePress(key, true, true) && !state.IsFirstDown(key, true)
                    && state.ObservePress(key, false, false), "down, repeat and up stay paired");
            }
            Require(!state.ConfirmPressModifiers(alt | Modifiers.LeftControl, true), "unrelated modifiers still veto mapping");
            state.ObserveHookModifier(alt, false, 120);
            state.ObserveDeviceAlt(alt, true, 100);
            Require(!state.ConfirmPressModifiers(alt, true) && state.HeldForOutput(alt) == Modifiers.None,
                "real Alt up wins over a delayed make and stale logical Alt");
            foreach (var key in new[] { PressKey.X, PressKey.N })
                Require(state.ConfirmPressModifiers(Modifiers.None, false) && rules.Find(key, state.Physical) == null,
                    "typing after release stays plain");
            state.ObserveHookModifier(alt, true, 150);
            state.ObserveDeviceAlt(alt, true, 150);
            state.ObserveDeviceAlt(alt, false, 120);
            Require(state.ConfirmPressModifiers(Modifiers.None, false), "a queued older break cannot end a new hold");
            state.ObserveDeviceAlt(alt, false, 160);
            Require(state.Physical == Modifiers.None, "device break ends a hold even when the hook missed the up");
            state.ObserveHookModifier(alt, true, 190);
            state.ObserveDeviceAlt(alt, true, 190);
            state.ResetAlt();
            Require(!state.ConfirmPressModifiers(alt, true), "desktop switch or disconnect invalidates device evidence");
        }

        private static void ModifierTaps()
        {
            var rule = new MappingRule { From = "Ctrl", To = "Escape" };
            var table = new MappingTable(new[] { rule, new MappingRule { From = "RightAlt", To = "Ctrl+B" } });
            Require(table.FindTap(Modifiers.LeftControl).Key == 27 && table.FindTap(Modifiers.RightControl).Key == 27,
                "generic tap maps either side");
            Require(table.FindTap(Modifiers.LeftAlt) == null && table.FindTap(Modifiers.RightAlt).Key == 'B', "sided tap");
            bool overlap = false;
            try { new MappingTable(new[] { rule, new MappingRule { From = "LeftCtrl", To = "Tab" } }); }
            catch (ArgumentException) { overlap = true; }
            Require(overlap, "generic and sided modifier taps cannot overlap");
            foreach (var side in new[] { Modifiers.LeftAlt, Modifiers.RightControl, Modifiers.LeftShift, Modifiers.LeftWin })
            {
                var state = new RemapStateMachine(Modifiers.None, vk => false);
                state.ObserveHookModifier(side, true, 1);
                state.TapCandidate = side;
                Require(!state.ObserveHookModifier(side, true, 2) && state.ObserveHookModifier(side, false, 3),
                    "only a solo release fires, including after a repeat");
                Require(!state.ObserveHookModifier(side, false, 4), "unmatched release cannot fire twice");
                state.ObserveHookModifier(side, true, 5);
                state.TapCandidate = side;
                state.TapCandidate = Modifiers.None; // Another key, mouse button or wheel.
                Require(!state.ObserveHookModifier(side, false, 6), "using the modifier for another input cancels its tap");
                state.ObserveHookModifier(side, true, 7);
                state.TapCandidate = side;
                state.ResetAlt();
                Require(!state.ObserveHookModifier(side, false, 8), "desktop or keyboard change cancels pending tap");
            }
        }

        private static void MappingPersistence()
        {
            var json = new JavaScriptSerializer();
            var settings = json.Deserialize<Settings>("{\"SideButton\":1}");
            Require(new MappingTable(settings.Mappings).Find(PressKey.X1, Modifiers.None) != null, "legacy side choice retained");
            var rule = new MappingRule { From = "Ctrl+Mouse4", To = "Shift+Mouse3" };
            var bindings = new[] { rule, new MappingRule { From = "F12", To = "RightAlt+PageDown" } };
            var table = settings.SaveMappings(bindings, delegate { });
            Require(table.Find(PressKey.X1, Modifiers.LeftControl).Key == (int)PressKey.Middle
                && table.Find(PressKey.X1, Modifiers.RightControl) != null, "generic Ctrl matches either side");
            Require(table.Find(PressKey.X1, Modifiers.LeftControl | Modifiers.LeftAlt) == null, "extra modifiers pass");
            Require(table.Find((PressKey)123, Modifiers.None).OutputModifiers(Modifiers.None) == Modifiers.RightAlt,
                "bare F12 can produce a sided shortcut");
            bool failed = false;
            try { table = settings.SaveMappings(new MappingRule[0], delegate { throw new IOException(); }); }
            catch (IOException) { failed = true; }
            Require(failed && settings.Mappings == bindings && table.Find(PressKey.X1, Modifiers.RightControl) != null,
                "failed save retains both the live table and previous settings");
            foreach (string bad in new[] { "LeftCtrl+Mouse4", "Ctrl++F", "Oops", "Ctrl+Ctrl+A" })
            {
                bool rejected = false;
                try { new MappingTable(new[] { rule, new MappingRule { From = bad, To = "F8" } }); }
                catch (ArgumentException) { rejected = true; }
                Require(rejected, "invalid or overlapping source " + bad);
            }
            var roundTrip = json.Deserialize<Settings>(json.Serialize(settings));
            Require(roundTrip.Mappings.Length == 2 && roundTrip.Mappings[0].From == rule.From, "custom JSON round trip");
            settings.SaveMappings(new MappingRule[0], delegate { });
            Require(json.Deserialize<Settings>(json.Serialize(settings)).Mappings.Length == 0, "empty list stays empty");
        }

        private static void ShortcutBatches()
        {
            var batch = new InputHooks.ShortcutBatch();
            // Advance every possible accepted prefix, then check that recovery rebalances
            // keys without pressing the requested output again.
            foreach (var key in new[] { (int)PressKey.C, (int)PressKey.Middle })
            foreach (var source in new[] { Modifiers.None, Modifiers.LeftAlt, Modifiers.RightWin | Modifiers.LeftShift })
            foreach (var target in new[] { Modifiers.None, Modifiers.RightControl, Modifiers.LeftWin | Modifiers.LeftShift })
            {
                int length = batch.Build(key, source, source, target);
                var plan = (InputHooks.StrokeStep[])batch.Steps.Clone();
                for (int accepted = 1; accepted <= length; accepted++)
                {
                    var held = new HashSet<int>();
                    if ((source & Modifiers.LeftAlt) != 0) held.Add(0xA4);
                    if ((source & Modifiers.RightWin) != 0) held.Add(0x5C);
                    if ((source & Modifiers.LeftShift) != 0) held.Add(0xA0);
                    var original = new HashSet<int>(held);
                    batch.Build(key, source, source, target);
                    for (int i = 0; i < accepted; i++) ApplyStroke(held, plan[i]);
                    if (accepted != length)
                    {
                        int count = batch.Recover(accepted, source, source, key);
                        for (int i = 0; i < count; i++)
                        {
                            Require(batch.Steps[i].Key != key || batch.Steps[i].Up, "partial recovery never repeats output");
                            ApplyStroke(held, batch.Steps[i]);
                        }
                    }
                    Require(held.SetEquals(original), "complete or partial shortcut restores held state");
                }
            }
        }

        private static void ApplyStroke(HashSet<int> held, InputHooks.StrokeStep step)
        {
            if (step.Up) held.Remove(step.Key);
            else held.Add(step.Key);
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
