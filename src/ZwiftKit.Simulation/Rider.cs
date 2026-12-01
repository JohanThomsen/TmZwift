namespace ZwiftKit.Simulation;

public enum RiderBehavior
{
    /// <summary>Rider keeps a cadence; power follows from gear + grade (shift up => more watts).</summary>
    HoldCadence,
    /// <summary>Rider keeps a power; cadence follows from gear + speed (shift up => lower cadence).</summary>
    HoldPower,
}

/// <summary>The simulated human on the bike. Change these properties while the simulation runs.</summary>
public sealed class Rider
{
    double _cadence = 90, _power = 200;

    public RiderBehavior Behavior { get; set; } = RiderBehavior.HoldCadence;
    public double TargetCadenceRpm { get => _cadence; set => _cadence = Math.Clamp(value, 0, 200); }
    public double TargetPowerWatts { get => _power; set => _power = Math.Clamp(value, 0, MaxPowerWatts); }
    public bool IsPedaling { get; set; } = true;

    /// <summary>
    /// In ERG mode, how much of the target the rider actually manages (100 = holds it exactly;
    /// below = fading / cadence too low; above = surging). Lets you test what happens off target.
    /// </summary>
    public double ErgOutputPercent { get; set; } = 100;

    /// <summary>How quickly the rider reaches the target (seconds, first-order lag).</summary>
    public double ResponseSeconds { get; set; } = 1.5;
    public double MaxPowerWatts { get; set; } = 1500;
    /// <summary>
    /// When catching up to a cadence (after a shift or from standstill) the rider puts out at
    /// most this many watts above what holding speed needs, and accelerates at most
    /// <see cref="MaxAccelerationMps2"/>. Keeps power spikes realistic.
    /// </summary>
    public double MaxSurgeWatts { get; set; } = 250;
    public double MaxAccelerationMps2 { get; set; } = 1.5;

    public double RiderMassKg { get; set; } = 75;
    public double BikeMassKg { get; set; } = 9;
    public double TotalMassKg => RiderMassKg + BikeMassKg;
}
