using System.Buffers.Binary;

namespace ZwiftKit.Protocol;

/// <summary>
/// Bluetooth Fitness Machine Service (FTMS) codecs, per the Bluetooth SIG FTMS spec.
/// Shared by the simulator (encode) and a real BLE implementation (decode).
/// </summary>
public static class Ftms
{
    // Indoor Bike Data flags (bit set = field present, except bit 0 which is inverted).
    const ushort MoreData = 1 << 0;           // 0 => Instantaneous Speed present
    const ushort AvgSpeed = 1 << 1;
    const ushort InstCadence = 1 << 2;
    const ushort AvgCadence = 1 << 3;
    const ushort TotalDistance = 1 << 4;
    const ushort ResistanceLevel = 1 << 5;
    const ushort InstPower = 1 << 6;
    const ushort AvgPower = 1 << 7;
    const ushort ExpendedEnergy = 1 << 8;
    const ushort HeartRate = 1 << 9;
    const ushort MetabolicEquivalent = 1 << 10;
    const ushort ElapsedTime = 1 << 11;
    const ushort RemainingTime = 1 << 12;

    public enum ControlOpCode : byte
    {
        RequestControl = 0x00,
        Reset = 0x01,
        SetTargetPower = 0x05,
        StartOrResume = 0x07,
        SetIndoorBikeSimulation = 0x11,
        ResponseCode = 0x80,
    }

    /// <summary>Encodes Indoor Bike Data (0x2AD2) with speed, cadence and power — what a Kickr Core sends.</summary>
    public static byte[] EncodeIndoorBikeData(double speedKmh, double cadenceRpm, int powerWatts)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(0), InstCadence | InstPower);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), (ushort)Math.Clamp(Math.Round(speedKmh * 100), 0, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), (ushort)Math.Clamp(Math.Round(cadenceRpm * 2), 0, ushort.MaxValue));
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(6), (short)Math.Clamp(powerWatts, short.MinValue, short.MaxValue));
        return b;
    }

    public sealed record IndoorBikeData(double? SpeedKmh, double? CadenceRpm, int? PowerWatts, int? HeartRateBpm);

    /// <summary>Decodes Indoor Bike Data, walking every optional field defined by the spec.</summary>
    public static IndoorBikeData DecodeIndoorBikeData(ReadOnlySpan<byte> d)
    {
        int i = 0;
        ushort flags = U16(d, ref i);
        double? speed = null, cadence = null; int? power = null, hr = null;

        if ((flags & MoreData) == 0) speed = U16(d, ref i) / 100.0;
        if ((flags & AvgSpeed) != 0) i += 2;
        if ((flags & InstCadence) != 0) cadence = U16(d, ref i) / 2.0;
        if ((flags & AvgCadence) != 0) i += 2;
        if ((flags & TotalDistance) != 0) i += 3;
        if ((flags & ResistanceLevel) != 0) i += 2;
        if ((flags & InstPower) != 0) { power = BinaryPrimitives.ReadInt16LittleEndian(d[i..]); i += 2; }
        if ((flags & AvgPower) != 0) i += 2;
        if ((flags & ExpendedEnergy) != 0) i += 5;
        if ((flags & HeartRate) != 0) hr = d[i++];
        if ((flags & MetabolicEquivalent) != 0) i += 1;
        if ((flags & ElapsedTime) != 0) i += 2;
        if ((flags & RemainingTime) != 0) i += 2;

        return new IndoorBikeData(speed, cadence, power, hr);
    }

    // ---- Control point (app -> trainer) ----

    public static byte[] EncodeRequestControl() => new[] { (byte)ControlOpCode.RequestControl };

    public static byte[] EncodeSetTargetPower(double watts)
    {
        var b = new byte[3];
        b[0] = (byte)ControlOpCode.SetTargetPower;
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(1), (short)Math.Clamp(Math.Round(watts), 0, short.MaxValue));
        return b;
    }

    public static byte[] EncodeSetIndoorBikeSimulation(SimulationParameters p)
    {
        var b = new byte[7];
        b[0] = (byte)ControlOpCode.SetIndoorBikeSimulation;
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(1), (short)Math.Clamp(Math.Round(p.WindSpeedMps * 1000), short.MinValue, short.MaxValue));
        BinaryPrimitives.WriteInt16LittleEndian(b.AsSpan(3), (short)Math.Clamp(Math.Round(p.GradePercent * 100), short.MinValue, short.MaxValue));
        b[5] = (byte)Math.Clamp(Math.Round(p.Crr * 10000), 0, 255);
        b[6] = (byte)Math.Clamp(Math.Round(p.WindResistanceKgPerM * 100), 0, 255);
        return b;
    }

    public abstract record ControlCommand;
    public sealed record RequestControlCommand : ControlCommand;
    public sealed record SetTargetPowerCommand(double Watts) : ControlCommand;
    public sealed record SetSimulationCommand(SimulationParameters Parameters) : ControlCommand;
    public sealed record UnknownCommand(byte OpCode) : ControlCommand;

    public static ControlCommand DecodeControlPoint(ReadOnlySpan<byte> d) => (ControlOpCode)d[0] switch
    {
        ControlOpCode.RequestControl => new RequestControlCommand(),
        ControlOpCode.SetTargetPower => new SetTargetPowerCommand(BinaryPrimitives.ReadInt16LittleEndian(d[1..])),
        ControlOpCode.SetIndoorBikeSimulation => new SetSimulationCommand(new SimulationParameters(
            GradePercent: BinaryPrimitives.ReadInt16LittleEndian(d[3..]) / 100.0,
            WindSpeedMps: BinaryPrimitives.ReadInt16LittleEndian(d[1..]) / 1000.0,
            Crr: d[5] / 10000.0,
            WindResistanceKgPerM: d[6] / 100.0)),
        _ => new UnknownCommand(d[0]),
    };

    /// <summary>Control point indication the trainer sends back: [0x80, request op code, result (0x01 = success)].</summary>
    public static byte[] EncodeResponse(byte requestOpCode, byte result = 0x01) => new[] { (byte)ControlOpCode.ResponseCode, requestOpCode, result };

    static ushort U16(ReadOnlySpan<byte> d, ref int i) { var v = BinaryPrimitives.ReadUInt16LittleEndian(d[i..]); i += 2; return v; }
}
