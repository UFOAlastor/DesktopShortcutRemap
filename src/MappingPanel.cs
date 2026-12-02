using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace DesktopShortcutRemap
{
    internal sealed class MappingPanel : UserControl
    {
        private readonly Settings settings;
        private readonly InputHooks hooks;
        private readonly Action save;
        private readonly ListView list = new ListView
        {
            View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true, MultiSelect = false,
            HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, AccessibleName = Ui.Get("MappingRules")
        };

        internal MappingPanel(Settings settings, InputHooks hooks, Action save)
        {
            this.settings = settings;
            this.hooks = hooks;
            this.save = save;
            Dock = DockStyle.Fill;
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            list.Columns.Add(Ui.Get("Trigger"));
            list.Columns.Add(Ui.Get("Output"));
            list.Resize += delegate
            {
                int width = Math.Max(100, (list.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 4) / 2);
                list.Columns[0].Width = list.Columns[1].Width = width;
            };
            var add = GameSettingsForm.Button(Ui.Get("Add"), delegate { Edit(-1); }, true);
            var edit = GameSettingsForm.Button(Ui.Get("Edit"), delegate { Edit(Selected); });
            var remove = GameSettingsForm.Button(Ui.Get("Delete"), delegate
            {
                if (Selected < 0) return;
                var rules = new List<MappingRule>(settings.Mappings);
                int index = Selected;
                rules.RemoveAt(index);
                Apply(rules.ToArray(), Math.Min(index, rules.Count - 1));
            });
            var reset = GameSettingsForm.Button(Ui.Get("Defaults"), delegate
            {
                if (MessageBox.Show(this, Ui.Get("ConfirmDefaults"), Ui.Get("DefaultsTitle"),
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                    Apply(MappingRule.Defaults(2), 0);
            });
            edit.Enabled = remove.Enabled = false;
            list.SelectedIndexChanged += delegate { edit.Enabled = remove.Enabled = Selected >= 0; };
            list.DoubleClick += delegate { if (Selected >= 0) Edit(Selected); };
            layout.Controls.Add(list, 0, 0);
            layout.Controls.Add(GameSettingsForm.Buttons(add, edit, remove, reset), 0, 1);
            var selection = new CheckBox { Text = Ui.Get("TaskViewSelection"), Checked = settings.TaskViewSelectionEnabled, AutoSize = true };
            selection.CheckedChanged += delegate
            {
                if (settings.TaskViewSelectionEnabled == selection.Checked) return;
                bool old = settings.TaskViewSelectionEnabled;
                settings.TaskViewSelectionEnabled = selection.Checked;
                try { save(); }
                catch (Exception ex) { settings.TaskViewSelectionEnabled = old; selection.Checked = old; TrayContext.ShowError(ex); return; }
                hooks.TaskViewSelectionEnabled = selection.Checked;
            };
            layout.Controls.Add(selection, 0, 2);
            Controls.Add(layout);
            Reload(-1);
        }

        private int Selected { get { return list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0]; } }

        private void Edit(int index)
        {
            using (var editor = new MappingEditor(index < 0 ? null : settings.Mappings[index]))
            {
                editor.SaveRule = delegate(MappingRule rule)
                {
                    var rules = new List<MappingRule>(settings.Mappings);
                    if (index < 0) rules.Add(rule);
                    else rules[index] = rule;
                    return Apply(rules.ToArray(), index < 0 ? rules.Count - 1 : index);
                };
                editor.ShowDialog(this);
            }
        }

        internal bool Apply(MappingRule[] rules, int selection)
        {
            try
            {
                hooks.Mappings = settings.SaveMappings(rules, save);
            }
            catch (Exception ex) { TrayContext.ShowError(ex); return false; }
            Reload(selection);
            return true;
        }

        private void Reload(int selection)
        {
            list.BeginUpdate();
            try
            {
                list.Items.Clear();
                foreach (var rule in settings.Mappings)
                    list.Items.Add(new ListViewItem(new[] { MappingRule.Display(rule.From), MappingRule.Display(rule.To) }));
                if (selection >= 0) list.Items[selection].Selected = true;
            }
            finally { list.EndUpdate(); }
            if (selection >= 0) list.EnsureVisible(selection);
        }
    }

    internal sealed class MappingEditor : Form
    {
        internal Func<MappingRule, bool> SaveRule;
        private readonly ChordPicker from, to;

        internal MappingEditor(MappingRule rule)
        {
            Text = rule == null ? Ui.Get("AddMapping") : Ui.Get("EditMapping");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = SystemColors.Window;
            var grid = new TableLayoutPanel { AutoSize = true, Padding = new Padding(18), ColumnCount = 1 };
            from = new ChordPicker(Ui.Get("Trigger"), rule == null ? "" : rule.From, true);
            to = new ChordPicker(Ui.Get("Output"), rule == null ? "" : rule.To, false);
            grid.Controls.Add(from, 0, 0);
            grid.Controls.Add(to, 0, 1);
            grid.Controls.Add(new Label { Text = Ui.Get("EntryExample"), AutoSize = true,
                Margin = new Padding(3, 0, 3, 10) }, 0, 2);
            var ok = GameSettingsForm.Button(Ui.Get("Save"), delegate
            {
                if (SaveRule(new MappingRule { From = from.Value, To = to.Value })) DialogResult = DialogResult.OK;
            }, true);
            var cancel = GameSettingsForm.Button(Ui.Get("Cancel"), delegate { DialogResult = DialogResult.Cancel; });
            var buttons = GameSettingsForm.Buttons(ok, cancel);
            buttons.Anchor = AnchorStyles.Right;
            grid.Controls.Add(buttons, 0, 3);
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(grid);
        }

        private sealed class ChordPicker : TableLayoutPanel
        {
            private readonly ComboBox input;
            private readonly CheckBox[] modifiers = new CheckBox[Chord.Families.Length];

            internal ChordPicker(string title, string value, bool trigger)
            {
                AutoSize = true;
                ColumnCount = 2;
                Margin = new Padding(0, 0, 0, 12);
                var label = new Label { Text = title, AutoSize = true };
                SetColumnSpan(label, 2);
                Controls.Add(label, 0, 0);
                input = new ComboBox { Width = 244, AccessibleName = title, MaxLength = 96, MaxDropDownItems = 12 };
                var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
                for (int i = 0; i < modifiers.Length; i++)
                {
                    string family = Chord.Families[i];
                    var box = new CheckBox { Text = family, AutoSize = true };
                    modifiers[i] = box;
                    row.Controls.Add(box);
                    box.Click += delegate
                    {
                        var parts = new List<string>(Parts());
                        Modifiers mask = Chord.ModifierMask(family);
                        parts.RemoveAll(part => (Chord.ModifierMask(part) & mask) != 0);
                        if (box.Checked)
                        {
                            int key = parts.FindIndex(part => Chord.ModifierMask(part) == Modifiers.None);
                            parts.Insert(key < 0 ? parts.Count : key, family);
                        }
                        input.Text = String.Join("+", parts.ToArray());
                    };
                }
                Controls.Add(row, 0, 1);
                SetColumnSpan(row, 2);
                input.TextChanged += delegate
                {
                    Modifiers selected = Modifiers.None;
                    foreach (string part in Parts()) selected |= Chord.ModifierMask(part);
                    foreach (var box in modifiers) box.Checked = (selected & Chord.ModifierMask(box.Text)) != 0;
                };
                // The editable text is the source of truth, including sided modifiers.
                // Offer complete chords so choosing a different main key preserves them.
                input.DropDown += delegate
                {
                    string current = input.Text;
                    var prefix = new List<string>();
                    foreach (string part in Parts())
                        if (Chord.ModifierMask(part) != Modifiers.None) prefix.Add(part);
                    string lead = prefix.Count == 0 ? "" : String.Join("+", prefix.ToArray()) + "+";
                    input.BeginUpdate();
                    try
                    {
                        input.Items.Clear();
                        foreach (string key in Chord.KeyNames(trigger && prefix.Count == 0)) input.Items.Add(lead + key);
                        input.Text = current;
                    }
                    finally { input.EndUpdate(); }
                };
                input.Text = value;
                Controls.Add(input, 0, 2);
                Controls.Add(new RecordButton(delegate(string chord) { input.Text = chord; input.Focus(); }, trigger), 1, 2);
            }

            private string[] Parts()
            { return input.Text.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries); }

            internal string Value { get { return input.Text.Trim(); } }
        }

        // Only records a single gesture explicitly requested inside the settings dialog.
        private sealed class RecordButton : Button
        {
            private readonly Action<string> accept;
            private readonly bool allowTap;
            private Modifiers recorded, tap;
            private bool recording, capturedClick;

            internal RecordButton(Action<string> accept, bool allowTap)
            {
                this.accept = accept;
                this.allowTap = allowTap;
                Text = Ui.Get("Record");
                AutoSize = true;
                MinimumSize = new Size(102, 0);
                FlatStyle = FlatStyle.System;
            }

            protected override void OnClick(EventArgs e)
            {
                if (capturedClick) { capturedClick = false; return; }
                recording = !recording;
                recorded = tap = Modifiers.None;
                Text = recording ? Ui.Get("RecordPrompt") : Ui.Get("Record");
                base.OnClick(e);
            }

            protected override void OnLostFocus(EventArgs e)
            {
                recording = false;
                Text = Ui.Get("Record");
                base.OnLostFocus(e);
            }

            public override bool PreProcessMessage(ref Message msg)
            {
                bool down = msg.Msg == 0x100 || msg.Msg == 0x104;
                if (recording && (down || msg.Msg == 0x101 || msg.Msg == 0x105))
                {
                    long flags = msg.LParam.ToInt64();
                    Modifiers side = InputHooks.GetModifier(msg.WParam.ToInt32(), (int)(flags >> 16) & 255, (flags & (1 << 24)) != 0);
                    if (side != Modifiers.None)
                    {
                        if (down && (recorded & side) == 0)
                        {
                            tap = recorded == Modifiers.None ? side : Modifiers.None;
                            recorded |= side;
                        }
                        if (!down)
                        {
                            recorded &= ~side;
                            if (allowTap && tap == side) Finish(null, side);
                            tap = Modifiers.None;
                        }
                        return true;
                    }
                    tap = Modifiers.None;
                    string key = Chord.NameFor(msg.WParam.ToInt32());
                    if (down && key != null) Finish(key, InputHooks.AsyncModifiers() | recorded);
                    return true;
                }
                return base.PreProcessMessage(ref msg);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                capturedClick = false;
                if (recording)
                {
                    string key = e.Button == MouseButtons.Left ? "Mouse1" : e.Button == MouseButtons.Right ? "Mouse2" :
                        e.Button == MouseButtons.Middle ? "Mouse3" : e.Button == MouseButtons.XButton1 ? "Mouse4" : "Mouse5";
                    capturedClick = true;
                    Finish(key, InputHooks.AsyncModifiers() | recorded);
                    return;
                }
                base.OnMouseDown(e);
            }

            private void Finish(string key, Modifiers mods)
            {
                var parts = new List<string>();
                for (int f = 0; f < Chord.Families.Length; f++)
                {
                    int side = ((int)mods >> (2 * f)) & 3;
                    if (side != 0) parts.Add((side == 1 ? "Left" : side == 2 ? "Right" : "") + Chord.Families[f]);
                }
                if (key != null) parts.Add(key);
                recording = false;
                Text = Ui.Get("Record");
                accept(String.Join("+", parts.ToArray()));
            }
        }
    }
}
