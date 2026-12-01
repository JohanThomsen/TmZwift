using ZwiftKit.Protocol;

namespace ZwiftKit;

// ---------------------------------------------------------------------------
// Hardware abstractions.
//
// Your app should depend only on these interfaces (and RideSession). Today they
// are implemented by ZwiftKit.Simulation; later a Bluetooth implementation
// (e.g. a ZwiftKit.Ble project using Windows.Devices.Bluetooth) implements the
// same interfaces, and nothing above this layer has to change.
// ---------------------------------------------------------------------------

/// <summary>A smart trainer such as a Wahoo Kickr Core (FTMS + Cycling Power).</summary>
public interface ITrainer
{
    /// <summary>Decoded trainer data (from the FTMS Indoor Bike Data characteristic).</summary>
    event EventHandler<TrainerSample>? DataReceived;

    /// <summary>Every raw BLE notification the device sent, for logging/debugging.</summary>
    event EventHandler<RawNotification>? RawNotificationReceived;

    /// <summary>ERG mode: the trainer holds this power regardless of cadence.</summary>
    Task SetErgModeAsync(double targetWatts, CancellationToken ct = default);

    /// <summary>SIM mode: the trainer simulates riding on this grade.</summary>
    Task SetSimulationAsync(SimulationParameters parameters, CancellationToken ct = default);

    /// <summary>
    /// Virtual gear ratio (chainring/cog) used by a trainer with a Zwift Cog. A real
    /// implementation either sends this via Zwift's proprietary protocol or emulates it by
    /// scaling the FTMS simulation; the simulator applies it directly in its physics.
    /// </summary>
    Task SetVirtualGearRatioAsync(double ratio, CancellationToken ct = default);
}

/// <summary>A pair of Zwift Play controllers (left + right).</summary>
public interface IPlayControllers
{
    event EventHandler<PlayButtonEvent>? ButtonChanged;
    event EventHandler<PlayPaddleEvent>? PaddleChanged;
    event EventHandler<RawNotification>? RawNotificationReceived;
}

// ---------------------------------------------------------------------------
// Data model
// ---------------------------------------------------------------------------

public enum PlaySide { Left, Right }

/// <summary>
/// Zwift Play buttons. Left controller: D-pad (Up/Down/Left/Right). Right controller:
/// Y/Z/A/B. Both: Shift (rear side button), On (Zwift logo / power button).
/// </summary>
public enum PlayButton { Up, Down, Left, Right, Y, Z, A, B, Shift, On }

public enum TrainerMode { Sim, Erg }

/// <param name="Timestamp">Time since the source started (simulated or real).</param>
public sealed record TrainerSample(
    TimeSpan Timestamp,
    double SpeedKmh,
    double CadenceRpm,
    int PowerWatts);

public sealed record SimulationParameters(
    double GradePercent,
    double WindSpeedMps = 0,
    double Crr = 0.004,
    double WindResistanceKgPerM = 0.20); // 0.5 * air density * CdA

public sealed record PlayButtonEvent(TimeSpan Timestamp, PlaySide Side, PlayButton Button, bool Pressed);

/// <param name="Value">Paddle tilt, 0 (released) .. 100 (fully pushed).</param>
/// <param name="Brake">Paddle squeeze ("brake"), 0 .. 100.</param>
public sealed record PlayPaddleEvent(TimeSpan Timestamp, PlaySide Side, int Value, int Brake = 0);

public sealed record GearChangedEvent(TimeSpan Timestamp, int PreviousGear, int Gear, double Ratio, bool AppliedToTrainer);

/// <summary>A raw GATT notification: which characteristic, which payload.</summary>
public sealed record RawNotification(TimeSpan Timestamp, string Device, Guid Characteristic, byte[] Data)
{
    public override string ToString() => $"{Timestamp:mm\\:ss\\.ff} {Device} {BleUuids.Name(Characteristic)} {Convert.ToHexString(Data)}";
}
