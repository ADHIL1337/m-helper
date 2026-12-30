using GHelper.Intel;
using System.Drawing.Drawing2D;

namespace GHelper.UI
{
    // Per-key colour editor for the MSI SteelSeries keyboard
    public class MsiKeysForm : RForm
    {
        // (label, key code, width in key units). Code 0 is a gap. Numpad starts at 16.25
        private static readonly (string Label, byte Code, float Width)[][] Rows =
        {
            new (string, byte, float)[] { ("Esc",41,1), ("F1",58,1), ("F2",59,1), ("F3",60,1), ("F4",61,1), ("F5",62,1), ("F6",63,1), ("F7",64,1), ("F8",65,1), ("F9",66,1), ("F10",67,1), ("F11",68,1), ("F12",69,1), ("PrtSc",70,1), ("ScrLk",71,1), ("Pause",72,1) },
            new (string, byte, float)[] { ("`",53,1), ("1",30,1), ("2",31,1), ("3",32,1), ("4",33,1), ("5",34,1), ("6",35,1), ("7",36,1), ("8",37,1), ("9",38,1), ("0",39,1), ("-",45,1), ("=",46,1), ("Bksp",42,2), ("Ins",73,1), ("",0,.25f), ("Num",83,1), ("/",84,1), ("*",85,1), ("-",86,1) },
            new (string, byte, float)[] { ("Tab",43,1.5f), ("Q",20,1), ("W",26,1), ("E",8,1), ("R",21,1), ("T",23,1), ("Y",28,1), ("U",24,1), ("I",12,1), ("O",18,1), ("P",19,1), ("[",47,1), ("]",48,1), ("\\",49,1.5f), ("Del",76,1), ("",0,.25f), ("7",95,1), ("8",96,1), ("9",97,1), ("+",87,1) },
            new (string, byte, float)[] { ("Caps",57,1.75f), ("A",4,1), ("S",22,1), ("D",7,1), ("F",9,1), ("G",10,1), ("H",11,1), ("J",13,1), ("K",14,1), ("L",15,1), (";",51,1), ("'",52,1), ("Enter",40,2.25f), ("PgUp",75,1), ("",0,.25f), ("4",92,1), ("5",93,1), ("6",94,1) },
            new (string, byte, float)[] { ("Shift",225,2.25f), ("Z",29,1), ("X",27,1), ("C",6,1), ("V",25,1), ("B",5,1), ("N",17,1), ("M",16,1), (",",54,1), (".",55,1), ("/",56,1), ("Shift",229,1.75f), ("↑",82,1), ("PgDn",78,1), ("",0,.25f), ("1",89,1), ("2",90,1), ("3",91,1), ("Ent",88,1) },
            new (string, byte, float)[] { ("Ctrl",224,1.25f), ("Fn",240,1), ("Win",227,1), ("Alt",226,1.25f), ("Space",44,6.5f), ("Alt",230,1), ("Ctrl",228,1), ("←",80,1), ("↓",81,1), ("→",79,1), ("",0,.25f), ("0",98,2), (".",99,1) },
        };

        private const float Columns = 20.25f;

        private readonly Dictionary<byte, Color> _colors = MsiKeyboard.LoadKeys();
        private readonly HashSet<byte> _selected = new();
        private readonly Panel _board = new() { Dock = DockStyle.Fill };
        private bool _dragging, _select;

        public MsiKeysForm()
        {
            Text = "Per-key colours";
            ClientSize = new Size(LogicalToDeviceUnits(900), LogicalToDeviceUnits(330));
            MinimumSize = Size;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
            AddButton(buttons, "Select all", () => _selected.UnionWith(Rows.SelectMany(r => r).Where(k => k.Code != 0).Select(k => k.Code)));
            AddButton(buttons, "WASD + arrows", () => _selected.UnionWith(new byte[] { 26, 4, 22, 7, 79, 80, 81, 82 }));
            AddButton(buttons, "Clear selection", () => _selected.Clear());
            AddButton(buttons, "Set colour...", PickColor);

            // Double buffering is protected on Panel
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(_board, true);
            _board.Paint += PaintBoard;
            _board.Resize += (_, _) => _board.Invalidate();
            _board.MouseDown += (_, e) =>
            {
                var code = KeyAt(e.Location);
                if (e.Button != MouseButtons.Left || code == 0) return;
                _dragging = true;
                _select = !_selected.Contains(code); // drag repeats what the first key did
                Mark(code);
            };
            _board.MouseMove += (_, e) => { if (_dragging) Mark(KeyAt(e.Location)); };
            _board.MouseUp += (_, _) => _dragging = false;

            Controls.Add(_board);
            Controls.Add(buttons);
            InitTheme(true);

            // Dark flat look, following the app theme
            BackColor = _board.BackColor = buttons.BackColor = formBack;
            foreach (Button button in buttons.Controls)
            {
                button.BackColor = buttonMain;
                button.ForeColor = foreMain;
                button.FlatAppearance.BorderSize = 0;
            }
        }

        private void AddButton(Control parent, string text, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Padding = new Padding(8, 2, 8, 2) };
            button.Click += (_, _) => { action(); _board.Invalidate(); };
            parent.Controls.Add(button);
        }

        private void Mark(byte code)
        {
            if (code == 0) return;
            if (_select ? _selected.Add(code) : _selected.Remove(code)) _board.Invalidate();
        }

        private void PickColor()
        {
            if (_selected.Count == 0)
            {
                MessageBox.Show(this, "Click or drag over keys first.", Text);
                return;
            }

            using var dialog = new ColorDialog { Color = ColorOf(_selected.First()), FullOpen = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;

            foreach (var code in _selected) _colors[code] = dialog.Color;
            MsiKeyboard.SaveKeys(_colors);
            AppConfig.Set("msi_kb_mode", MsiKeyboard.PerKey);
            Task.Run(() => MsiKeyboard.ApplySaved());
        }

        private Color ColorOf(byte code) => _colors.TryGetValue(code, out var c) ? c : MsiKeyboard.SavedColor;

        private IEnumerable<(string Label, byte Code, RectangleF Rect)> KeyRects()
        {
            float w = _board.ClientSize.Width / (Columns + .5f), h = _board.ClientSize.Height / (Rows.Length + .5f);
            for (int row = 0; row < Rows.Length; row++)
            {
                float x = .25f;
                foreach (var key in Rows[row])
                {
                    if (key.Code != 0)
                        yield return (key.Label, key.Code, new RectangleF(x * w + 1, (row + .25f) * h + 1, key.Width * w - 2, h - 2));
                    x += key.Width;
                }
            }
        }

        private byte KeyAt(Point point) => KeyRects().FirstOrDefault(k => k.Rect.Contains(point)).Code;

        // Outlined keys: the border shows the key colour, a white inner ring marks selection
        private void PaintBoard(object? sender, PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int border = LogicalToDeviceUnits(1), ring = LogicalToDeviceUnits(2), inset = LogicalToDeviceUnits(3), radius = LogicalToDeviceUnits(3);

            foreach (var (label, code, rect) in KeyRects())
            {
                var key = Rectangle.Round(rect);
                var color = ColorOf(code);
                if (color.R + color.G + color.B < 120) color = Color.FromArgb(90, 90, 90); // keep dark keys visible

                using (var path = RComboBox.RoundedRect(key, radius, radius))
                using (var fill = new SolidBrush(buttonSecond))
                using (var pen = new Pen(color, border))
                {
                    e.Graphics.FillPath(fill, path);
                    e.Graphics.DrawPath(pen, path);
                }

                if (_selected.Contains(code))
                {
                    key.Inflate(-inset, -inset);
                    using var path = RComboBox.RoundedRect(key, radius, radius);
                    using var pen = new Pen(foreMain, ring);
                    e.Graphics.DrawPath(pen, path);
                }

                TextRenderer.DrawText(e.Graphics, label, Font, Rectangle.Round(rect), foreMain,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            }
        }
    }
}
