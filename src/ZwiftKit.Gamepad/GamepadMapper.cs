namespace ZwiftKit.Gamepad;

/// <summary>
/// Turns a <see cref="RideSession"/> (simulated or real devices) into virtual XInput controller state:
///   • ERG → R2: the trainer is kept in ERG mode at a target that depends on the road grade
///     (<see cref="IErgTargetPolicy"/>); R2 is 100 % while measured power is at least target − tolerance.
///   • Zwift Play paddle tilt → left stick X (left paddle = left, right paddle = right)
///   • Zwift Play buttons → Xbox buttons per <see cref="MappingConfig.Buttons"/> (default: A → A)
/// Thread-safe: real BLE devices raise events on background threads.
/// </summary>
public sealed class GamepadMapper : IDisposable
{
    readonly RideSession _session;
    readonly IVirtualGamepad _pad;
    readonly object _lock = new();
    readonly HashSet<(PlaySide, PlayButton)> _pressed = new();
    readonly Dictionary<PlaySide, int> _tilt = new() { [PlaySide.Left] = 0, [PlaySide.Right] = 0 };
    MappingConfig _config;
    IErgTargetPolicy _policy;
    double _gradePercent;
    int _lastPower;
    double? _ergSentWatts;   // what the trainer was last told; null = mapper isn't controlling ERG
    GamepadState _state = GamepadState.Neutral;
    bool _submittedOnce;

    public GamepadMapper(RideSession session, IVirtualGamepad pad, MappingConfig config, IErgTargetPolicy? policy = null)
    {
        _session = session;
        _pad = pad;
        _config = config;
        _policy = policy ?? LinearGradeErgTargetPolicy.Instance;

        _session.TrainerData += OnTrainerData;
        _session.ButtonChanged += OnButton;
        _session.PaddleChanged += OnPaddle;
        Refresh();
    }

    /// <summary>Raised whenever the output state changes (after it has been submitted to the pad).</summary>
    public event EventHandler<GamepadState>? StateChanged;

    /// <summary>Raised if sending the ERG target to the trainer fails.</summary>
    public event EventHandler<Exception>? Error;

    public GamepadState State { get { lock (_lock) return _state; } }
    public int LastPowerWatts { get { lock (_lock) return _lastPower; } }

    /// <summary>
    /// Current road grade. Today it's set by hand (or by the simulator); later it can come from
    /// the game. Changing it recalculates the ERG target and sends it to the trainer.
    /// </summary>
    public double GradePercent
    {
        get { lock (_lock) return _gradePercent; }
        set { lock (_lock) _gradePercent = value; Refresh(); }
    }

    /// <summary>The ERG target for the current grade.</summary>
    public double ErgTargetWatts { get { lock (_lock) return Target(); } }

    /// <summary>R2 is held at 100 % at this power and above (target minus tolerance).</summary>
    public double R2OnAtWatts { get { lock (_lock) return OnAt(Target()); } }

    public MappingConfig Config
    {
        get { lock (_lock) return _config; }
        set { lock (_lock) _config = value; Refresh(); }
    }

    public IErgTargetPolicy TargetPolicy
    {
        get { lock (_lock) return _policy; }
        set { lock (_lock) _policy = value; Refresh(); }
    }

    /// <summary>Re-evaluate everything, e.g. after editing <see cref="Config"/> in place.</summary>
    public void Refresh()
    {
        SyncTrainer();
        Publish();
    }

    double Target() => _policy.GetTargetWatts(_config.Erg, _gradePercent);

    /// <summary>One-sided: only falling short of the target releases R2; surging above it doesn't.</summary>
    double OnAt(double target) => target * (1 - Math.Clamp(_config.Erg.TolerancePercent, 0, 100) / 100);

    /// <summary>Keeps the trainer's mode/target in line with the config (only sends when something changed).</summary>
    void SyncTrainer()
    {
        Func<Task>? command = null;
        lock (_lock)
        {
            if (_config.Erg.Enabled)
            {
                double target = Math.Round(Target());
                if (_ergSentWatts != target)
                {
                    _ergSentWatts = target;
                    command = () => _session.SetErgAsync(target);
                }
            }
            else if (_ergSentWatts is not null)
            {
                // ERG mapping switched off: hand the trainer back to SIM mode at the current grade.
                _ergSentWatts = null;
                double grade = _gradePercent;
                command = () => _session.SetGradeAsync(grade);
            }
        }
        if (command is not null)
            command().ContinueWith(t => Error?.Invoke(this, t.Exception!.GetBaseException()), TaskContinuationOptions.OnlyOnFaulted);
    }

    void OnTrainerData(object? sender, TrainerSample s)
    {
        lock (_lock) _lastPower = s.PowerWatts;
        Publish();
    }

    void OnButton(object? sender, PlayButtonEvent e)
    {
        lock (_lock)
        {
            if (e.Pressed) _pressed.Add((e.Side, e.Button));
            else _pressed.Remove((e.Side, e.Button));
        }
        Publish();
    }

    void OnPaddle(object? sender, PlayPaddleEvent e)
    {
        lock (_lock) _tilt[e.Side] = e.Value;
        Publish();
    }

    bool R2On()
    {
        if (!_config.Erg.Enabled) return false;
        double target = Target();
        if (target <= 0) return false;
        return _lastPower >= OnAt(target);
    }

    GamepadState Compute()
    {
        var buttons = XButtons.None;
        foreach (var m in _config.Buttons)
            if (_pressed.Contains((m.Side, m.Button))) buttons |= m.Target;

        short stickX = 0;
        var paddles = _config.Paddles;
        if (paddles.Enabled)
        {
            double x = Scale(_tilt[PlaySide.Right], paddles.DeadzonePercent) - Scale(_tilt[PlaySide.Left], paddles.DeadzonePercent);
            if (paddles.Invert) x = -x;
            stickX = (short)Math.Round(Math.Clamp(x, -1, 1) * short.MaxValue);
        }

        return GamepadState.Neutral with
        {
            Buttons = buttons,
            RightTrigger = R2On() ? byte.MaxValue : (byte)0,
            LeftThumbX = stickX,
        };
    }

    /// <summary>0..100 paddle tilt → 0..1 with the deadzone removed and the remaining range rescaled.</summary>
    static double Scale(int tilt, int deadzonePercent)
    {
        double dz = Math.Clamp(deadzonePercent, 0, 99);
        return tilt <= dz ? 0 : Math.Min(1, (tilt - dz) / (100 - dz));
    }

    void Publish()
    {
        GamepadState state;
        lock (_lock)
        {
            state = Compute();
            if (_submittedOnce && state == _state) return;
            _state = state;
            _submittedOnce = true;
            _pad.Submit(state);
        }
        StateChanged?.Invoke(this, state);
    }

    public void Dispose()
    {
        _session.TrainerData -= OnTrainerData;
        _session.ButtonChanged -= OnButton;
        _session.PaddleChanged -= OnPaddle;
        _pad.Submit(GamepadState.Neutral); // don't leave R2 held down
    }
}
