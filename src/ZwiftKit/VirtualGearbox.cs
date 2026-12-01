namespace ZwiftKit;

/// <summary>
/// Virtual drivetrain used with a Zwift Cog: the physical gear never changes, the app
/// picks a virtual ratio and the trainer adjusts resistance accordingly.
/// </summary>
public sealed class VirtualGearbox
{
    /// <summary>
    /// 24 gears approximating Zwift's default virtual gear table (ratio = chainring/cog).
    /// Replace with your own table if you have exact values.
    /// </summary>
    public static readonly IReadOnlyList<double> ZwiftDefaultRatios = new[]
    {
        0.75, 0.87, 0.99, 1.11, 1.23, 1.38, 1.53, 1.68, 1.86, 2.04, 2.22, 2.40,
        2.61, 2.82, 3.03, 3.24, 3.49, 3.74, 3.99, 4.24, 4.54, 4.84, 5.14, 5.49,
    };

    readonly IReadOnlyList<double> _ratios;

    public VirtualGearbox(IReadOnlyList<double>? ratios = null, int startGear = 12)
    {
        _ratios = ratios ?? ZwiftDefaultRatios;
        if (_ratios.Count == 0) throw new ArgumentException("At least one gear is required.", nameof(ratios));
        Gear = Math.Clamp(startGear, 1, _ratios.Count);
    }

    /// <summary>Current gear, 1-based (1 = easiest).</summary>
    public int Gear { get; private set; }
    public int GearCount => _ratios.Count;
    public double Ratio => _ratios[Gear - 1];
    public IReadOnlyList<double> Ratios => _ratios;

    public bool ShiftUp() => SetGear(Gear + 1);
    public bool ShiftDown() => SetGear(Gear - 1);

    public bool SetGear(int gear)
    {
        if (gear < 1 || gear > _ratios.Count || gear == Gear) return false;
        Gear = gear;
        return true;
    }
}
