using GHelper.Peripherals.Mouse;

namespace GHelper.UI
{
    // Laid out like the ASUS mouse window. Sizes are at 96 DPI and scaled by the form
    public class AtkMouseSettings : RForm
    {
        private const int Edge = 14;
        private const int Inner = 372;

        private static readonly int[] DebounceValues = { 1, 2, 4, 8, 15, 20 };
        private static readonly int[] SleepValues = { 30, 60, 120, 180, 300, 1200, 1500, 1800 };

        private readonly AtkMouse _mouse;

        private readonly Label _battery = new();
        private readonly RButton[] _tiles = new RButton[4];
        private readonly RColorButton _color = new() { Text = "Color" };
        private readonly RNumericUpDown _dpi = new() { Minimum = AtkMouse.MinDpi, Maximum = AtkMouse.MaxDpi, Increment = 50, TextAlign = HorizontalAlignment.Center };
        private readonly Slider _slider = new() { Max = AtkMouse.MaxDpi, Min = AtkMouse.MinDpi, Step = 50 };
        private readonly RComboBox _rate = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly RComboBox _debounce = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly RComboBox _sleep = new() { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox _snapping = new() { Text = "Angle Snapping" };
        private readonly CheckBox _motionSync = new() { Text = "Motion Sync" };
        private readonly CheckBox _ripple = new() { Text = "Ripple Correction" };
        private readonly RButton _sync = new() { Text = "Synchronize with mouse", Secondary = true };
        private readonly Label _status = new();
        private readonly List<Panel> _headers = new();

        private readonly SemaphoreSlim _gate = new(1, 1); // one mouse operation at a time
        private readonly System.Windows.Forms.Timer _poll = new() { Interval = 400 };
        private readonly System.Windows.Forms.Timer _applyDpi = new() { Interval = 500 };

        private AtkMouse.Settings? _settings;
        private bool _rendering;
        private int _editStage;

        public AtkMouseSettings(AtkMouse mouse)
        {
            _mouse = mouse;

            SuspendLayout();
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Text = mouse.GetDisplayName();
            Font = new Font("Segoe UI", 9F);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;

            Place(_battery, Edge, 12, 250, 26);
            _battery.Font = new Font("Segoe UI", 11F, FontStyle.Bold);

            Header("Performance", 46);

            for (int i = 0; i < _tiles.Length; i++)
            {
                int stage = i;
                _tiles[i] = new RButton
                {
                    TextImageRelation = TextImageRelation.ImageAboveText,
                    BorderColor = Color.Transparent,
                    Visible = false,
                };
                _tiles[i].Click += async (_, _) => await Apply(() => _mouse.SetActiveStage(stage), "DPI stage");
                Place(_tiles[i], Edge + i * 94, 84, 90, 62);
            }

            Place(new Label { Text = "DPI", TextAlign = ContentAlignment.MiddleLeft }, Edge, 154, 80, 26);
            Place(_color, Edge + Inner - 120, 152, 120, 30);

            Place(new Label { Text = AtkMouse.MinDpi.ToString(), ForeColor = Color.Gray }, Edge, 192, 60, 20);
            Place(_dpi, Edge + 126, 188, 120, 26);
            Place(new Label { Text = AtkMouse.MaxDpi.ToString(), ForeColor = Color.Gray, TextAlign = ContentAlignment.TopRight }, Edge + Inner - 60, 192, 60, 20);
            Place(_slider, Edge, 218, Inner, 24);

            Row("Polling Rate", _rate, 252);
            Place(_snapping, Edge, 288, 200, 26);
            Place(_motionSync, Edge, 316, 200, 26);
            Place(_ripple, Edge, 344, 200, 26);
            Row("Button Debounce", _debounce, 376);

            Header("Energy Settings", 416);
            Row("Auto Sleep After", _sleep, 454);

            Place(_sync, Edge, 494, Inner, 34);
            Place(_status, Edge, 532, Inner, 22);

            foreach (int rate in AtkMouse.PollingRates) _rate.Items.Add(rate + " Hz");
            foreach (int ms in DebounceValues) _debounce.Items.Add(ms + " ms");
            foreach (int seconds in SleepValues) _sleep.Items.Add(seconds < 60 ? seconds + " Seconds" : seconds / 60 + " Minutes");

            ClientSize = new Size(Inner + Edge * 2, 562);
            ResumeLayout(false);
            PerformLayout();

            InitTheme(true);
            foreach (var header in _headers) header.BackColor = buttonSecond;

            _rate.SelectionChangeCommitted += async (_, _) =>
            {
                int rate = AtkMouse.PollingRates[_rate.SelectedIndex];
                await Apply(() => _mouse.SetPollingRate(rate), "Polling rate");
            };
            _debounce.SelectionChangeCommitted += async (_, _) =>
            {
                int ms = DebounceValues[_debounce.SelectedIndex];
                await Apply(() => _mouse.SetDebounce(ms), "Debounce");
            };
            _sleep.SelectionChangeCommitted += async (_, _) =>
            {
                int seconds = SleepValues[_sleep.SelectedIndex];
                await Apply(() => _mouse.SetSleep(seconds), "Sleep time");
            };
            _snapping.Click += async (_, _) => { bool on = _snapping.Checked; await Apply(() => _mouse.SetAngleSnapping(on), "Angle snapping"); };
            _motionSync.Click += async (_, _) => { bool on = _motionSync.Checked; await Apply(() => _mouse.SetMotionSync(on), "Motion sync"); };
            _ripple.Click += async (_, _) => { bool on = _ripple.Checked; await Apply(() => _mouse.SetRippleControl(on), "Ripple correction"); };

            _slider.ValueChanged += (_, _) =>
            {
                if (!_rendering) _dpi.Value = Math.Clamp(_slider.Value, AtkMouse.MinDpi, AtkMouse.MaxDpi);
            };
            _dpi.ValueChanged += (_, _) =>
            {
                if (_rendering || _settings is null) return;
                _rendering = true;
                _slider.Value = (int)_dpi.Value;
                _rendering = false;
                _editStage = _settings.ActiveStage;
                _applyDpi.Stop();
                _applyDpi.Start();
            };
            _applyDpi.Tick += async (_, _) =>
            {
                if (MouseButtons != MouseButtons.None) return; // still dragging
                _applyDpi.Stop();
                int stage = _editStage, dpi = (int)_dpi.Value;
                await Apply(() => _mouse.SetStageDpi(stage, dpi), $"DPI {stage + 1}");
            };

            _color.Click += async (_, _) => await PickColor();
            _sync.Click += async (_, _) => await Reload();

            Shown += async (_, _) =>
            {
                PositionWindow();
                await Reload();
            };
            _poll.Tick += async (_, _) => await PollStage();
            _poll.Start();
            FormClosed += (_, _) =>
            {
                _poll.Dispose();
                _applyDpi.Dispose();
            };
        }

        private void Place(Control control, int x, int y, int width, int height)
        {
            control.SetBounds(x, y, width, height);
            Controls.Add(control);
        }

        private void Header(string title, int y)
        {
            var panel = new Panel();
            var label = new Label { Text = title, Font = new Font("Segoe UI", 9F, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
            label.SetBounds(8, 0, 250, 30);
            panel.Controls.Add(label);
            _headers.Add(panel);
            Place(panel, Edge, y, Inner, 30);
        }

        private void Row(string title, Control control, int y)
        {
            Place(new Label { Text = title, TextAlign = ContentAlignment.MiddleLeft }, Edge, y, 180, 28);
            Place(control, Edge + Inner - 180, y, 180, 28);
        }

        // Left of the main window, like the other peripheral windows
        private void PositionWindow()
        {
            var main = Program.settingsForm;
            Top = Height > main.Height ? main.Top + main.Height - Height : main.Top;
            Left = main.Left - Width - 5;
        }

        private async Task Apply(Func<bool> write, string what)
        {
            await _gate.WaitAsync();
            bool ok;
            try
            {
                if (IsDisposed) return;
                _status.Text = "Saving...";
                ok = await Task.Run(write);
            }
            finally
            {
                _gate.Release();
            }

            if (IsDisposed) return;
            await Reload();
            if (!IsDisposed) _status.Text = ok ? what + " saved" : what + " not changed. Move the mouse and retry.";
        }

        private async Task Reload()
        {
            await _gate.WaitAsync();
            AtkMouse.Settings? settings;
            try
            {
                if (IsDisposed) return;
                if (_settings is null) _status.Text = "Reading...";
                settings = await Task.Run(() =>
                {
                    _mouse.ReadBattery();
                    return _mouse.ReadSettings();
                });
            }
            finally
            {
                _gate.Release();
            }
            if (IsDisposed) return;

            if (settings is null)
            {
                _status.Text = "Mouse not responding. Move it and synchronize.";
                return;
            }

            _settings = settings;
            Render(settings);
            _status.Text = "";
        }

        private void Render(AtkMouse.Settings settings)
        {
            _rendering = true;

            _battery.Text = $"Battery {_mouse.Battery}%" + (_mouse.Charging ? " (charging)" : "");

            for (int i = 0; i < _tiles.Length; i++)
            {
                var tile = _tiles[i];
                tile.Visible = i < settings.DpiStages.Length;
                if (!tile.Visible) continue;

                Color colour = settings.DpiColors[i];
                tile.Text = $"DPI {i + 1}\n{settings.DpiStages[i]}";
                tile.Image = ControlHelper.ResizeImage(ControlHelper.TintImage(Properties.Resources.lighting_dot_32, colour), ControlHelper.Scale);
                tile.BorderColor = colour;
                tile.Activated = i == settings.ActiveStage;
                tile.Invalidate();
            }

            if (settings.ActiveStage < settings.DpiStages.Length)
            {
                _color.SwatchColor = settings.DpiColors[settings.ActiveStage];
                if (!_applyDpi.Enabled)
                {
                    int dpi = Math.Clamp(settings.DpiStages[settings.ActiveStage], AtkMouse.MinDpi, AtkMouse.MaxDpi);
                    _dpi.Value = dpi;
                    _slider.Value = dpi;
                }
            }

            _rate.SelectedIndex = Array.IndexOf(AtkMouse.PollingRates, settings.PollingRate);
            _debounce.SelectedIndex = Array.IndexOf(DebounceValues, settings.DebounceMs);
            _sleep.SelectedIndex = Array.IndexOf(SleepValues, settings.SleepSeconds);
            _snapping.Checked = settings.AngleSnapping;
            _motionSync.Checked = settings.MotionSync;
            _ripple.Checked = settings.RippleControl;

            _rendering = false;
        }

        private async Task PickColor()
        {
            if (_settings is null || _settings.ActiveStage >= _settings.DpiColors.Length) return;

            int stage = _settings.ActiveStage;
            Color current = _settings.DpiColors[stage];
            Color picked = current;

            using (var dialog = new RColorPicker(current))
            {
                dialog.ColorChanged += c => picked = c;
                dialog.ShowDialog(this);
            }

            // Write once, after the picker closes
            if (picked.ToArgb() != current.ToArgb())
                await Apply(() => _mouse.SetStageColor(stage, picked), "DPI colour");
        }

        // Follow the DPI button on the mouse
        private async Task PollStage()
        {
            if (_settings is null || _applyDpi.Enabled || !Visible || !_gate.Wait(0)) return;
            int? stage;
            try
            {
                stage = await Task.Run(_mouse.ReadActiveStage);
            }
            finally
            {
                _gate.Release();
            }

            if (IsDisposed || _settings is null || stage is null || stage == _settings.ActiveStage) return;
            _settings = _settings with { ActiveStage = stage.Value };
            Render(_settings);
        }
    }
}
