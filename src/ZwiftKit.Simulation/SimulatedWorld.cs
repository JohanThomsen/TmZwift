namespace ZwiftKit.Simulation;

public enum TrainerControlProtocol
{
    /// <summary>Zwift trainer protocol (what Zwift uses with a Zwift Cog trainer).</summary>
    ZwiftHub,
    /// <summary>Standard FTMS for ERG/SIM; the gear ratio still goes over the Zwift protocol (FTMS has no equivalent).</summary>
    Ftms,
}

public sealed class SimulationOptions
{
    public TrainerControlProtocol TrainerProtocol { get; init; } = TrainerControlProtocol.ZwiftHub;
    /// <summary>Encrypt the Zwift Play channel (ECDH + AES-CCM) like the Zwift app does.</summary>
    public bool PlayEncryption { get; init; }
    public ZwiftKit.Protocol.ZwiftPlayCryptoOptions? PlayCryptoOptions { get; init; }

    /// <summary>Physics step size.</summary>
    public double StepSeconds { get; init; } = 0.05;
    /// <summary>How often the trainer notifies data (Kickr Core is roughly 4 Hz).</summary>
    public double TrainerDataIntervalSeconds { get; init; } = 0.25;
    /// <summary>Gaussian power-meter noise, as a percentage (0 = perfectly smooth).</summary>
    public double PowerNoisePercent { get; init; } = 0;
    public int Seed { get; init; } = 1;
}

/// <summary>
/// Owns simulated time and the simulated devices. Hand <see cref="Trainer"/> and
/// <see cref="Controllers"/> to your app as <see cref="ITrainer"/>/<see cref="IPlayControllers"/>,
/// then drive the rider through <see cref="Rider"/> and <see cref="Controllers"/>.
///
/// Time only moves when you call <see cref="Advance"/>, so tests are deterministic.
/// For real-time use, call Advance with the elapsed wall-clock time (see the demo).
/// </summary>
public sealed class SimulatedWorld
{
    double _t;

    public SimulatedWorld(SimulationOptions? options = null)
    {
        Options = options ?? new SimulationOptions();
        Trainer = new SimulatedKickrCore(this, Options.Seed);
        Controllers = new SimulatedZwiftPlay(this);
    }

    public SimulationOptions Options { get; }
    public Rider Rider { get; } = new();
    public SimulatedKickrCore Trainer { get; }
    public SimulatedZwiftPlay Controllers { get; }

    public double TimeSeconds => _t;
    public TimeSpan Time => TimeSpan.FromSeconds(_t);

    public void Advance(TimeSpan duration) => Advance(duration.TotalSeconds);

    public void Advance(double seconds)
    {
        double end = _t + seconds;
        Controllers.RunDue(_t);
        while (_t < end - 1e-9)
        {
            double dt = Math.Min(Options.StepSeconds, end - _t);
            Trainer.Step(_t, dt);
            _t = Math.Round(_t + dt, 9); // avoid float drift in timestamps
            Trainer.EmitIfDue(_t);
            Controllers.RunDue(_t);
        }
    }
}
