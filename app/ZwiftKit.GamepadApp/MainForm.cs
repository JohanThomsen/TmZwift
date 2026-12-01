using System.ComponentModel;
using System.Diagnostics;
using ZwiftKit.Gamepad;
using ZwiftKit.Simulation;

namespace ZwiftKit.GamepadApp;

/// <summary>
/// Left: simulated hardware (stand-in until real devices exist).
/// Middle: mapping configuration. Right: live virtual-controller output.
/// </summary>
public sealed class MainForm : Form
{
    // ---- Devices + mapping ----
    readonly SimulatedWorld _world = new(new SimulationOptions { PowerNoisePercent = 2 });
    readonly RideSession _session;
    readonly IVirtualGamepad _pad;
    readonly GamepadMapper _mapper;
    MappingConfig _config;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    bool _loading;

    // ---- Simulator controls ----
    readonly TrackBar _riderOutput = new() { Minimum = 0, Maximum = 150, Value = 100, TickFrequency = 10, Width = 260 };
    readonly Label _riderOutputLabel = new() { AutoSize = true };
    readonly NumericUpDown _grade = Num(-30, 30, 1, 0.5m, 0);
    readonly GameGradeServer _gameGrade = new();
    readonly CheckBox _useGame = new() { Text = "Grade from Trackmania plugin, port", AutoSize = true };
    readonly NumericUpDown _gamePort = Num(1024, 65535, 0, 1, GameGradeServer.DefaultPort);
    readonly Label _gameStatus = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(330, 0) };
    readonly CheckBox _pedaling = new() { Text = "Pedaling", Checked = true, AutoSize = true };
    readonly Label _gearLabel = new() { AutoSize = true, Font = new Font(DefaultFont, FontStyle.Bold) };
    readonly TrackBar _leftPaddle = new() { Minimum = 0, Maximum = 100, Width = 125, TickFrequency = 25 };
    readonly TrackBar _rightPaddle = new() { Minimum = 0, Maximum = 100, Width = 125, TickFrequency = 25 };

    // ---- Mapping controls ----
    readonly CheckBox _powerEnabled = new() { Text = "Enabled", AutoSize = true };
    readonly NumericUpDown _ergTarget = Num(0, 2000, 0, 5, 200);
    readonly NumericUpDown _wattsPerGrade = Num(-100, 100, 1, 1, 0);
    readonly NumericUpDown _tolerance = Num(0, 50, 0, 1, 10);
    readonly Label _thresholdNow = new() { AutoSize = true, ForeColor = Color.DimGray };
    readonly CheckBox _paddlesEnabled = new() { Text = "Enabled", AutoSize = true };
    readonly NumericUpDown _deadzone = Num(0, 50, 0, 1, 5);
    readonly CheckBox _invert = new() { Text = "Invert (swap left/right)", AutoSize = true };
    readonly DataGridView _buttonGrid = new()
    {
        Width = 380, Height = 170, AllowUserToAddRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
    };
    BindingList<ButtonMapping> _buttonRows = new();
    readonly Label _savedLabel = new() { AutoSize = true, ForeColor = Color.DimGray };

    // ---- Output controls ----
    readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(330, 0), Font = new Font(DefaultFont, FontStyle.Bold) };
    readonly LinkLabel _driverLink = new() { Text = "Install ViGEmBus (virtual controller driver)", AutoSize = true, Visible = false };
    readonly Label _powerOut = new() { AutoSize = true };
    readonly ProgressBar _r2Bar = new() { Minimum = 0, Maximum = 255, Width = 260, Height = 22 };
    readonly Label _r2Label = new() { AutoSize = true, Font = new Font(DefaultFont, FontStyle.Bold) };
    readonly StickBar _stickBar = new() { Width = 260, Height = 22 };
    readonly Label _stickLabel = new() { AutoSize = true };
    readonly Label _buttonsOut = new() { AutoSize = true, Font = new Font(DefaultFont.FontFamily, 11, FontStyle.Bold) };

    public MainForm()
    {
        Text = "ZwiftKit → XInput";
        ClientSize = new Size(1180, 640);
        MinimumSize = new Size(1000, 600);

        _config = MappingConfig.LoadOrDefault();
        _session = new RideSession(_world.Trainer, _world.Controllers);
        _session.StartAsync().GetAwaiter().GetResult();

        _pad = ViGEmXboxGamepad.CreateOrPreview();
        _mapper = new GamepadMapper(_session, _pad, _config);
        _mapper.Error += (_, e) => BeginInvoke(() => _savedLabel.Text = $"Trainer error: {e.Message}");

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(8) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
        layout.Controls.Add(BuildSimulatorPanel(), 0, 0);
        layout.Controls.Add(BuildMappingPanel(), 1, 0);
        layout.Controls.Add(BuildOutputPanel(), 2, 0);
        Controls.Add(layout);

        LoadConfigIntoControls();
        ApplyGameServer();
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
    }

    // ===================================================================== simulator

    Control BuildSimulatorPanel()
    {
        var p = Column("Simulated hardware (Kickr Core + Zwift Play)");

        p.Controls.Add(Header("Rider"));
        p.Controls.Add(Row(new Label { Text = "Output vs. ERG target:", AutoSize = true }, _riderOutputLabel));
        p.Controls.Add(_riderOutput);
        _riderOutput.ValueChanged += (_, _) => _world.Rider.ErgOutputPercent = _riderOutput.Value;
        _pedaling.CheckedChanged += (_, _) => _world.Rider.IsPedaling = _pedaling.Checked;
        p.Controls.Add(_pedaling);

        p.Controls.Add(Header("Road"));
        p.Controls.Add(Row(new Label { Text = "Grade %:", AutoSize = true }, _grade));
        _grade.ValueChanged += async (_, _) =>
        {
            double grade = (double)_grade.Value;
            _mapper.GradePercent = grade;                                  // ERG on: new target is sent
            if (!_config.Erg.Enabled) await _session.SetGradeAsync(grade); // ERG off: plain SIM mode
        };
        p.Controls.Add(Row(_useGame, _gamePort));
        p.Controls.Add(_gameStatus);

        // Grade from the game arrives on a background thread; apply it through the Grade box so
        // manual and game grades take exactly the same path.
        _gameGrade.GradeReceived += (_, g) => OnUiThread(() => SetGradeFromGame(g));
        _gameGrade.NoCar += (_, _) => OnUiThread(() => SetGradeFromGame(0));

        p.Controls.Add(Header("Zwift Play — gears"));
        p.Controls.Add(Row(
            HoldButton("◀ L shift", PlaySide.Left, PlayButton.Shift),
            HoldButton("R shift ▶", PlaySide.Right, PlayButton.Shift),
            _gearLabel));

        p.Controls.Add(Header("Zwift Play — buttons (hold to press)"));
        p.Controls.Add(Row(
            HoldButton("A", PlaySide.Right, PlayButton.A), HoldButton("B", PlaySide.Right, PlayButton.B),
            HoldButton("Y", PlaySide.Right, PlayButton.Y), HoldButton("Z", PlaySide.Right, PlayButton.Z),
            HoldButton("R On", PlaySide.Right, PlayButton.On)));
        p.Controls.Add(Row(
            HoldButton("↑", PlaySide.Left, PlayButton.Up), HoldButton("↓", PlaySide.Left, PlayButton.Down),
            HoldButton("←", PlaySide.Left, PlayButton.Left), HoldButton("→", PlaySide.Left, PlayButton.Right),
            HoldButton("L On", PlaySide.Left, PlayButton.On)));

        p.Controls.Add(Header("Zwift Play — paddles (drag; springs back)"));
        p.Controls.Add(Row(new Label { Text = "Left", AutoSize = true }, _leftPaddle, new Label { Text = "Right", AutoSize = true }, _rightPaddle));
        WirePaddle(_leftPaddle, PlaySide.Left);
        WirePaddle(_rightPaddle, PlaySide.Right);
        return p.Parent!;
    }

    Button HoldButton(string text, PlaySide side, PlayButton button)
    {
        var b = new Button { Text = text, Size = new Size(text.Length > 2 ? 64 : 44, 30) };
        b.MouseDown += (_, _) => _world.Controllers.Press(side, button);
        b.MouseUp += (_, _) => _world.Controllers.Release(side, button);
        return b;
    }

    void WirePaddle(TrackBar bar, PlaySide side)
    {
        bar.ValueChanged += (_, _) => _world.Controllers.SetPaddle(side, bar.Value);
        bar.MouseUp += (_, _) => bar.Value = 0;
    }

    // ===================================================================== mapping

    Control BuildMappingPanel()
    {
        var p = Column("Mapping → Xbox controller");

        p.Controls.Add(Header("ERG → R2 (100 % while power is on target)"));
        p.Controls.Add(_powerEnabled);
        p.Controls.Add(Row(new Label { Text = "ERG target on flat (W):", AutoSize = true }, _ergTarget));
        p.Controls.Add(Row(new Label { Text = "Change per % grade (W):", AutoSize = true }, _wattsPerGrade));
        p.Controls.Add(Row(new Label { Text = "R2 tolerance below target (%):", AutoSize = true }, _tolerance));
        p.Controls.Add(_thresholdNow);

        p.Controls.Add(Header("Paddles → left stick X (left paddle ←, right paddle →)"));
        p.Controls.Add(_paddlesEnabled);
        p.Controls.Add(Row(new Label { Text = "Deadzone (%):", AutoSize = true }, _deadzone));
        p.Controls.Add(_invert);

        p.Controls.Add(Header("Buttons"));
        _buttonGrid.Columns.Add(EnumColumn<PlaySide>("Side", nameof(ButtonMapping.Side), 25));
        _buttonGrid.Columns.Add(EnumColumn<PlayButton>("Zwift Play button", nameof(ButtonMapping.Button), 35));
        _buttonGrid.Columns.Add(EnumColumn<XButtons>("Xbox button", nameof(ButtonMapping.Target), 40));
        _buttonGrid.AutoGenerateColumns = false;
        _buttonGrid.CurrentCellDirtyStateChanged += (_, _) => { if (_buttonGrid.IsCurrentCellDirty) _buttonGrid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        _buttonGrid.CellValueChanged += (_, _) => ConfigChanged();
        _buttonGrid.DataError += (_, e) => e.ThrowException = false;
        p.Controls.Add(_buttonGrid);

        var add = new Button { Text = "Add", AutoSize = true };
        add.Click += (_, _) => { _buttonRows.Add(new ButtonMapping(PlaySide.Right, PlayButton.B, XButtons.B)); ConfigChanged(); };
        var remove = new Button { Text = "Remove selected", AutoSize = true };
        remove.Click += (_, _) =>
        {
            foreach (DataGridViewRow row in _buttonGrid.SelectedRows) if (row.DataBoundItem is ButtonMapping m) _buttonRows.Remove(m);
            ConfigChanged();
        };
        p.Controls.Add(Row(add, remove));

        var save = new Button { Text = "Save", AutoSize = true };
        save.Click += (_, _) => Save();
        var reset = new Button { Text = "Reset to defaults", AutoSize = true };
        reset.Click += (_, _) => { _config = new MappingConfig(); _mapper.Config = _config; LoadConfigIntoControls(); ApplyGameServer(); };
        p.Controls.Add(Row(save, reset));
        p.Controls.Add(_savedLabel);

        foreach (var n in new[] { _ergTarget, _wattsPerGrade, _tolerance, _deadzone, _gamePort }) n.ValueChanged += (_, _) => ConfigChanged();
        foreach (var c in new[] { _powerEnabled, _paddlesEnabled, _invert, _useGame }) c.CheckedChanged += (_, _) => ConfigChanged();
        return p.Parent!;
    }

    static DataGridViewComboBoxColumn EnumColumn<T>(string header, string property, int weight) where T : struct, Enum => new()
    {
        HeaderText = header,
        DataPropertyName = property,
        DataSource = Enum.GetValues<T>(),
        ValueType = typeof(T),
        FillWeight = weight,
        FlatStyle = FlatStyle.Flat,
    };

    void LoadConfigIntoControls()
    {
        _loading = true;
        _powerEnabled.Checked = _config.Erg.Enabled;
        _ergTarget.Value = Clamp(_ergTarget, _config.Erg.TargetWatts);
        _wattsPerGrade.Value = Clamp(_wattsPerGrade, _config.Erg.WattsPerGradePercent);
        _tolerance.Value = Clamp(_tolerance, _config.Erg.TolerancePercent);
        _paddlesEnabled.Checked = _config.Paddles.Enabled;
        _deadzone.Value = Clamp(_deadzone, _config.Paddles.DeadzonePercent);
        _invert.Checked = _config.Paddles.Invert;
        _useGame.Checked = _config.Game.Enabled;
        _gamePort.Value = Clamp(_gamePort, _config.Game.Port);
        _buttonRows = new BindingList<ButtonMapping>(_config.Buttons); // edits go straight into the config's list
        _buttonGrid.DataSource = _buttonRows;
        _loading = false;
    }

    void ConfigChanged()
    {
        if (_loading) return;
        _config.Erg.Enabled = _powerEnabled.Checked;
        _config.Erg.TargetWatts = (double)_ergTarget.Value;
        _config.Erg.WattsPerGradePercent = (double)_wattsPerGrade.Value;
        _config.Erg.TolerancePercent = (double)_tolerance.Value;
        _config.Paddles.Enabled = _paddlesEnabled.Checked;
        _config.Paddles.DeadzonePercent = (int)_deadzone.Value;
        _config.Paddles.Invert = _invert.Checked;
        _config.Game.Enabled = _useGame.Checked;
        _config.Game.Port = (int)_gamePort.Value;
        ApplyGameServer();
        _mapper.Refresh();
        _savedLabel.Text = "Unsaved changes";
    }

    void Save()
    {
        try
        {
            _config.Save();
            _savedLabel.Text = $"Saved to {MappingConfig.DefaultPath}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _savedLabel.Text = $"Could not save: {e.Message}";
        }
    }

    // ===================================================================== output

    Control BuildOutputPanel()
    {
        var p = Column("Virtual Xbox controller output");
        p.Controls.Add(_status);
        _driverLink.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("https://github.com/nefarius/ViGEmBus/releases") { UseShellExecute = true });
        p.Controls.Add(_driverLink);

        p.Controls.Add(Header("Power"));
        p.Controls.Add(_powerOut);
        p.Controls.Add(Header("R2 (right trigger)"));
        p.Controls.Add(_r2Bar);
        p.Controls.Add(_r2Label);
        p.Controls.Add(Header("Left stick X"));
        p.Controls.Add(_stickBar);
        p.Controls.Add(_stickLabel);
        p.Controls.Add(Header("Buttons held"));
        p.Controls.Add(_buttonsOut);
        return p.Parent!;
    }

    void OnTick()
    {
        _world.Advance(_clock.Elapsed.TotalSeconds - _world.TimeSeconds);

        var s = _mapper.State;
        _status.Text = _pad.Status;
        _status.ForeColor = _pad.IsConnected ? Color.ForestGreen : Color.DarkOrange;
        _driverLink.Visible = !_pad.IsConnected;

        _riderOutputLabel.Text = $"{_riderOutput.Value} %";
        _gearLabel.Text = $"Gear {_session.Gearbox.Gear}/{_session.Gearbox.GearCount}";
        _gameStatus.Text = GameStatusText();
        _grade.Enabled = !(_config.Game.Enabled && _gameGrade.IsClientConnected); // the game is driving it
        var target = _mapper.ErgTargetWatts;
        var onAt = _mapper.R2OnAtWatts;
        _thresholdNow.Text = _config.Erg.Enabled
            ? $"ERG target now: {target:0} W at {_mapper.GradePercent:+0.0;-0.0;0.0}% grade\nR2 on at {onAt:0} W and above"
            : "ERG mapping off (trainer in SIM mode, R2 never pressed)";
        _powerOut.Text = $"{_mapper.LastPowerWatts} W   (trainer: {_session.Mode} {(_session.Mode == TrainerMode.Erg ? $"{_session.ErgTargetWatts:0} W" : "")})";

        _r2Bar.Value = s.RightTrigger;
        _r2Label.Text = s.RightTrigger > 0 ? "ON (100 %)" : "OFF (0 %)";
        _r2Label.ForeColor = s.RightTrigger > 0 ? Color.ForestGreen : Color.DimGray;

        _stickBar.Value = s.LeftThumbX;
        _stickLabel.Text = $"{s.LeftThumbX,6}  ({s.LeftThumbX * 100.0 / short.MaxValue:+0;-0;0} %)";
        _buttonsOut.Text = s.Buttons == XButtons.None ? "—" : s.Buttons.ToString();
    }

    void SetGradeFromGame(double grade)
    {
        if (!_config.Game.Enabled) return;
        _grade.Value = Math.Clamp((decimal)Math.Round(grade, 2), _grade.Minimum, _grade.Maximum);
    }

    /// <summary>Starts, restarts (port changed) or stops the listener to match the config.</summary>
    void ApplyGameServer()
    {
        if (!_config.Game.Enabled) { _gameGrade.Stop(); return; }
        if (!_gameGrade.IsListening || _gameGrade.Port != _config.Game.Port) _gameGrade.Start(_config.Game.Port);
    }

    void OnUiThread(Action action)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
    }

    string GameStatusText()
    {
        if (!_config.Game.Enabled) return "Off: grade is set by hand above.";
        if (!_gameGrade.IsListening) return $"Not listening: {_gameGrade.Error ?? "stopped"}";
        if (!_gameGrade.IsClientConnected) return $"Waiting for the Trackmania plugin on 127.0.0.1:{_gameGrade.Port}…";
        return _gameGrade.LastGrade is { } g ? $"Trackmania connected, grade {g:+0.0;-0.0;0.0} %" : "Trackmania connected, no car (menu)";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _timer.Stop();
        _gameGrade.Dispose();
        _mapper.Dispose(); // returns the pad to neutral
        _pad.Dispose();
        _session.Dispose();
        base.OnFormClosing(e);
    }

    // ===================================================================== layout helpers

    static FlowLayoutPanel Column(string title)
    {
        var box = new GroupBox { Text = title, Dock = DockStyle.Fill, Padding = new Padding(8) };
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
        box.Controls.Add(flow);
        return flow;
    }

    static Label Header(string text) => new()
    {
        Text = text, AutoSize = true, Margin = new Padding(0, 12, 0, 2),
        Font = new Font(DefaultFont, FontStyle.Bold), ForeColor = Color.SteelBlue,
    };

    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        foreach (var c in controls)
        {
            if (c is Label) c.Margin = new Padding(3, 7, 3, 3);
            row.Controls.Add(c);
        }
        return row;
    }

    static NumericUpDown Num(decimal min, decimal max, int decimals, decimal step, decimal value) => new()
    {
        Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = step, Value = value, Width = 80,
    };

    static decimal Clamp(NumericUpDown n, double v) => Math.Clamp((decimal)v, n.Minimum, n.Maximum);

    /// <summary>Horizontal bar centred at 0 showing a stick axis (-32768..32767).</summary>
    sealed class StickBar : Control
    {
        short _value;
        public StickBar() { DoubleBuffered = true; }
        public short Value { get => _value; set { if (_value == value) return; _value = value; Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            g.FillRectangle(SystemBrushes.ControlLight, r);
            int mid = r.Width / 2;
            int len = (int)(Value / (double)short.MaxValue * mid);
            var fill = len >= 0 ? new Rectangle(mid, 2, len, r.Height - 4) : new Rectangle(mid + len, 2, -len, r.Height - 4);
            g.FillRectangle(Brushes.SteelBlue, fill);
            g.DrawLine(Pens.Black, mid, 0, mid, r.Height);
            g.DrawRectangle(SystemPens.ControlDark, 0, 0, r.Width - 1, r.Height - 1);
        }
    }
}
