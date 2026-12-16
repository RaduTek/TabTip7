using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace TabTip7
{
    /// <summary>Settings dialog. Values live in HKCU\Software\TabTip7.</summary>
    internal sealed class SettingsForm : Form
    {
        readonly Action applied;
        readonly CheckBox startOnLogon, hint, hintLarge, alignField;
        readonly ComboBox feedback, shape, tabSide;
        readonly NumericUpDown speed, decayDelay, decayFade, fontScale, pressFade, kbSlide, tabPeek, tabSlide, tabCollapse, tabAutoHide;
        readonly TrackBar tabSwipe;
        bool resetSize;

        public SettingsForm(Action applied)
        {
            this.applied = applied;
            Text = "Input Panel Settings";
            Icon = Assets.AppIcon;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true; // the keyboard is topmost too; this keeps the dialog above it
            ShowInTaskbar = true;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Padding = new Padding(10), Dock = DockStyle.Fill };
            var tabs = new TabControl { Dock = DockStyle.Fill };
            root.Controls.Add(tabs);

            TableLayoutPanel g = AddPage(tabs, "General");
            startOnLogon = AddCheck(g, "Start when I log on", Settings.StartOnLogon);
            hint = AddCheck(g, "Show the keyboard icon next to text fields I tap", !Settings.Get("hint", "on").Equals("off", StringComparison.OrdinalIgnoreCase));

            hintLarge = AddCheck(g, "Use a larger keyboard icon", Settings.Get("hintsize", "normal").Equals("large", StringComparison.OrdinalIgnoreCase));

            g = AddPage(tabs, "Touch feedback");
            FeedbackStyle style;
            Settings.TryParseFeedback(Settings.Get("feedback", "touch"), out style);
            feedback = AddCombo(g, "Feedback style:", new[] { "Touch", "Pen" }, style == FeedbackStyle.Pen ? 1 : 0);
            speed = AddNumber(g, "Right-click ring speed:", 0.1m, 10m, 1, Settings.GetSpeed("rightclickspeed", 2.0), "x");
            decayDelay = AddNumber(g, "Fade a finished ring after:", 0, 600000, 0, Settings.GetInt("holddecaydelay", 3000, 0, 600000), "ms (0 = never)");
            decayFade = AddNumber(g, "Ring fade-out time:", 0, 60000, 0, Settings.GetInt("holddecayfade", 1000, 0, 60000), "ms");

            g = AddPage(tabs, "Keyboard");
            shape = AddCombo(g, "Layout:", new[] { "ANSI (US, rectangular Enter)", "ISO (European, L-shaped Enter)" },
                Settings.Get("keyboardshape", "ansi").Equals("iso", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            fontScale = AddNumber(g, "Key label size:", 0.5m, 3m, 2, Settings.GetDouble("keyfontscale", 1.3, 0.5, 3), "x");
            pressFade = AddNumber(g, "Pressed key fade time:", 0, 10000, 0, Settings.GetInt("keypressdecay", 750, 0, 10000), "ms");
            kbSlide = AddNumber(g, "Slide animation:", 0, 5000, 0, Settings.GetInt("kbslidems", 250, 0, 5000), "ms (0 = none)");
            alignField = AddCheck(g, "Line up with the text field when opened from its icon (instead of centering)",
                Settings.Get("kbalignfield", "off").Equals("on", StringComparison.OrdinalIgnoreCase));
            var reset = new Button { Text = "Reset keyboard size", AutoSize = true, Anchor = AnchorStyles.Left };
            reset.Click += (s, e) => { resetSize = true; reset.Enabled = false; reset.Text = "Size will be reset"; };
            g.Controls.Add(reset);
            g.SetColumnSpan(reset, 2);

            g = AddPage(tabs, "Edge tab");
            tabSide = AddCombo(g, "Screen edge:", new[] { "Left", "Right" },
                Settings.Get("tabside", "left").Equals("right", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
            tabPeek = AddNumber(g, "Visible when tucked in:", 0, 200, 0, Settings.GetInt("tabpeek", 5, 0, 200), "px at 100% scaling");
            tabSlide = AddNumber(g, "Slide animation:", 0, 5000, 0, Settings.GetInt("tabslidems", 150, 0, 5000), "ms");
            tabCollapse = AddNumber(g, "Slide back in after a touch:", 0, 600000, 0, Settings.GetInt("tabcollapsedelay", 3000, 0, 600000), "ms");

            tabSwipe = AddSlider(g, "Swipe distance to open the keyboard:", 10, 200, Settings.GetInt("tabswipedist", 80, 10, 200), "px at 100% scaling");
            tabAutoHide = AddNumber(g, "Hide the tab when idle for:", 0, 600000, 0, Settings.GetInt("tabautohide", 5000, 0, 600000), "ms (0 = never; touch the screen to bring it back)");

            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
            var cancel = new Button { Text = "Cancel", MinimumSize = new Size(80, 0), AutoSize = true };
            cancel.Click += (s, e) => Close(); // shown modeless, so DialogResult alone would not close it
            var ok = new Button { Text = "OK", MinimumSize = new Size(80, 0), AutoSize = true };
            ok.Click += (s, e) => { Save(); Close(); };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            root.Controls.Add(buttons);

            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(root);
        }

        static TableLayoutPanel AddPage(TabControl tabs, string title)
        {
            var page = new TabPage(title) { Padding = new Padding(8), UseVisualStyleBackColor = true };
            var grid = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Top, BackColor = Color.Transparent };
            page.Controls.Add(grid);
            tabs.TabPages.Add(page);
            return grid;
        }

        protected override void OnLoad(EventArgs e)
        {
            // Size the tab control to fit the tallest / widest page.
            var tabs = (TabControl)Controls[0].Controls[0];
            Size need = Size.Empty;
            foreach (TabPage p in tabs.TabPages)
            {
                Size ps = p.Controls[0].GetPreferredSize(Size.Empty);
                need = new Size(Math.Max(need.Width, ps.Width), Math.Max(need.Height, ps.Height));
            }
            Rectangle disp = tabs.DisplayRectangle;
            var pad = new Size(tabs.Width - disp.Width, tabs.Height - disp.Height);
            tabs.MinimumSize = new Size(need.Width + pad.Width + 16, need.Height + pad.Height + 16);
            base.OnLoad(e);

            // The size changed after StartPosition placed the window, so center it again.
            PerformLayout();
            Rectangle wa = Display.WorkArea;
            Location = new Point(wa.Left + Math.Max(0, (wa.Width - Width) / 2), wa.Top + Math.Max(0, (wa.Height - Height) / 2));
        }

        static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, MinimumSize = new Size(175, 0), Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 8, 3) };
        }

        static CheckBox AddCheck(TableLayoutPanel g, string text, bool value)
        {
            var c = new CheckBox { Text = text, Checked = value, AutoSize = true, Anchor = AnchorStyles.Left };
            g.Controls.Add(c);
            g.SetColumnSpan(c, 2);
            return c;
        }

        static ComboBox AddCombo(TableLayoutPanel g, string label, string[] items, int selected)
        {
            g.Controls.Add(Caption(label));
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
            c.Items.AddRange(items);
            c.SelectedIndex = selected;
            g.Controls.Add(c);
            return c;
        }

        /// <summary>An input control with its unit label right after it, in the grid's second column.</summary>
        static Label AddWithUnit(TableLayoutPanel g, Control input, string unit)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
            var text = new Label { Text = unit, AutoSize = true, MaximumSize = new Size(220, 0), Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 3, 3) };
            row.Controls.Add(input);
            row.Controls.Add(text);
            g.Controls.Add(row);
            return text;
        }

        static NumericUpDown AddNumber(TableLayoutPanel g, string label, decimal min, decimal max, int decimals, double value, string unit)
        {
            g.Controls.Add(Caption(label));
            var n = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                DecimalPlaces = decimals,
                Increment = decimals == 0 ? (max > 1000 ? 50 : 1) : 0.1m,
                Width = 90,
                Value = Math.Max(min, Math.Min(max, (decimal)value)),
                TextAlign = HorizontalAlignment.Right
            };
            AddWithUnit(g, n, unit);
            return n;
        }

        static TrackBar AddSlider(TableLayoutPanel g, string label, int min, int max, int value, string unit)
        {
            g.Controls.Add(Caption(label));
            var t = new TrackBar
            {
                Minimum = min,
                Maximum = max,
                Value = Math.Max(min, Math.Min(max, value)),
                TickFrequency = 10,
                SmallChange = 1,
                LargeChange = 10,
                Width = 200,
                AutoSize = false,
                Height = 32
            };
            Label text = AddWithUnit(g, t, t.Value + " " + unit);
            t.ValueChanged += (s, e) => text.Text = t.Value + " " + unit;
            return t;
        }

        static string Num(NumericUpDown n) { return n.Value.ToString(CultureInfo.InvariantCulture); }

        void Save()
        {
            Settings.StartOnLogon = startOnLogon.Checked;
            Settings.Set("hint", hint.Checked ? "on" : "off");
            Settings.Set("hintsize", hintLarge.Checked ? "large" : "normal");
            Settings.Set("feedback", feedback.SelectedIndex == 1 ? "pen" : "touch");
            Settings.Set("rightclickspeed", Num(speed));
            Settings.Set("holddecaydelay", Num(decayDelay));
            Settings.Set("holddecayfade", Num(decayFade));
            Settings.Set("kbalignfield", alignField.Checked ? "on" : "off");
            Settings.Set("keyboardshape", shape.SelectedIndex == 1 ? "iso" : "ansi");
            Settings.Set("keyfontscale", Num(fontScale));
            Settings.Set("keypressdecay", Num(pressFade));
            Settings.Set("kbslidems", Num(kbSlide));
            Settings.Set("tabside", tabSide.SelectedIndex == 1 ? "right" : "left");
            Settings.Set("tabpeek", Num(tabPeek));
            Settings.Set("tabslidems", Num(tabSlide));
            Settings.Set("tabcollapsedelay", Num(tabCollapse));
            Settings.Set("tabswipedist", tabSwipe.Value.ToString(CultureInfo.InvariantCulture));
            Settings.Set("tabautohide", Num(tabAutoHide));
            if (resetSize)
            {
                Settings.Remove("kbwidth");
                Settings.Remove("kbheight");
            }
            applied();
        }
    }
}
