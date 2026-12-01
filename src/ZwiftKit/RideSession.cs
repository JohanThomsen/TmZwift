namespace ZwiftKit;

public enum ShiftDirection { Down = -1, Up = 1 }

public sealed class RideSessionOptions
{
    public IReadOnlyList<double>? GearRatios { get; init; }
    public int StartGear { get; init; } = 12;

    /// <summary>
    /// Which controller buttons shift. Default matches Zwift: left rear shift button =
    /// easier, right rear shift button = harder.
    /// </summary>
    public IReadOnlyDictionary<(PlaySide Side, PlayButton Button), ShiftDirection> ShiftMapping { get; init; } =
        new Dictionary<(PlaySide, PlayButton), ShiftDirection>
        {
            [(PlaySide.Left, PlayButton.Shift)] = ShiftDirection.Down,
            [(PlaySide.Right, PlayButton.Shift)] = ShiftDirection.Up,
        };
}

/// <summary>
/// The piece your app talks to. It wires a trainer and Zwift Play controllers together
/// and owns the virtual gearbox (the Zwift Cog has one physical cog; gears are virtual).
/// Works the same whether the devices are simulated or real.
/// </summary>
public sealed class RideSession : IDisposable
{
    readonly ITrainer _trainer;
    readonly IPlayControllers _controllers;
    readonly RideSessionOptions _options;
    TimeSpan _lastTimestamp;

    public RideSession(ITrainer trainer, IPlayControllers controllers, RideSessionOptions? options = null)
    {
        _trainer = trainer;
        _controllers = controllers;
        _options = options ?? new RideSessionOptions();
        Gearbox = new VirtualGearbox(_options.GearRatios, _options.StartGear);

        _trainer.DataReceived += OnTrainerData;
        _controllers.ButtonChanged += OnButton;
        _controllers.PaddleChanged += OnPaddle;
    }

    public VirtualGearbox Gearbox { get; }
    public TrainerMode Mode { get; private set; } = TrainerMode.Sim;
    public SimulationParameters Simulation { get; private set; } = new(0);
    public double ErgTargetWatts { get; private set; }
    public TrainerSample? Latest { get; private set; }

    public event EventHandler<TrainerSample>? TrainerData;
    public event EventHandler<PlayButtonEvent>? ButtonChanged;
    public event EventHandler<PlayPaddleEvent>? PaddleChanged;
    public event EventHandler<GearChangedEvent>? GearChanged;
    public event EventHandler<Exception>? Error;

    /// <summary>Puts the trainer in SIM mode on a flat road in the start gear.</summary>
    public Task StartAsync(CancellationToken ct = default) => SetSimulationAsync(Simulation, ct);

    public async Task SetSimulationAsync(SimulationParameters parameters, CancellationToken ct = default)
    {
        Mode = TrainerMode.Sim;
        Simulation = parameters;
        await _trainer.SetSimulationAsync(parameters, ct);
        await _trainer.SetVirtualGearRatioAsync(Gearbox.Ratio, ct);
    }

    public Task SetGradeAsync(double gradePercent, CancellationToken ct = default) =>
        SetSimulationAsync(Simulation with { GradePercent = gradePercent }, ct);

    public async Task SetErgAsync(double watts, CancellationToken ct = default)
    {
        Mode = TrainerMode.Erg;
        ErgTargetWatts = watts;
        await _trainer.SetErgModeAsync(watts, ct);
    }

    public Task<bool> ShiftUpAsync(CancellationToken ct = default) => ShiftAsync(ShiftDirection.Up, ct);
    public Task<bool> ShiftDownAsync(CancellationToken ct = default) => ShiftAsync(ShiftDirection.Down, ct);

    public async Task<bool> ShiftAsync(ShiftDirection direction, CancellationToken ct = default)
    {
        int previous = Gearbox.Gear;
        bool changed = direction == ShiftDirection.Up ? Gearbox.ShiftUp() : Gearbox.ShiftDown();
        if (!changed) return false;

        // Like Zwift, shifting is ignored by the trainer in ERG mode (gear is still tracked).
        bool apply = Mode == TrainerMode.Sim;
        if (apply) await _trainer.SetVirtualGearRatioAsync(Gearbox.Ratio, ct);
        GearChanged?.Invoke(this, new GearChangedEvent(_lastTimestamp, previous, Gearbox.Gear, Gearbox.Ratio, apply));
        return true;
    }

    void OnTrainerData(object? sender, TrainerSample s)
    {
        _lastTimestamp = s.Timestamp;
        Latest = s;
        TrainerData?.Invoke(this, s);
    }

    void OnButton(object? sender, PlayButtonEvent e)
    {
        _lastTimestamp = e.Timestamp;
        ButtonChanged?.Invoke(this, e);
        if (e.Pressed && _options.ShiftMapping.TryGetValue((e.Side, e.Button), out var dir))
            Observe(ShiftAsync(dir));
    }

    void OnPaddle(object? sender, PlayPaddleEvent e)
    {
        _lastTimestamp = e.Timestamp;
        PaddleChanged?.Invoke(this, e);
    }

    void Observe(Task task) =>
        task.ContinueWith(t => Error?.Invoke(this, t.Exception!.GetBaseException()), TaskContinuationOptions.OnlyOnFaulted);

    public void Dispose()
    {
        _trainer.DataReceived -= OnTrainerData;
        _controllers.ButtonChanged -= OnButton;
        _controllers.PaddleChanged -= OnPaddle;
    }
}
