namespace ZwiftKit.Protocol;

/// <summary>
/// The Zwift trainer protocol ("Zwift Hub" / Kickr Core Zwift One / trainers with a Zwift Cog),
/// as documented by community reverse engineering:
/// https://www.makinolo.com/blog/2024/10/20/zwift-trainer-protocol/
///
/// Same GATT service as Zwift Play (<see cref="BleUuids.ZwiftService"/>), but NOT encrypted.
///   1. Write "RideOn" to <see cref="BleUuids.ZwiftSyncRx"/>; the trainer indicates "RideOn" on <see cref="BleUuids.ZwiftSyncTx"/>.
///   2. Write <see cref="CommandType"/> messages (ERG target, simulation, gear ratio) to ZwiftSyncRx.
///   3. Receive <see cref="RidingDataType"/> notifications on <see cref="BleUuids.ZwiftAsyncNotify"/>.
/// Every message is one type byte followed by a protobuf body.
/// </summary>
public static class ZwiftHubProtocol
{
    public const byte InfoRequestType = 0x00;
    public const byte RidingDataType = 0x03;
    public const byte CommandType = 0x04;

    public static readonly byte[] RideOn = "RideOn"u8.ToArray();

    public static bool IsRideOn(ReadOnlySpan<byte> data) => data.StartsWith(RideOn);

    // ---- HubRidingData (0x03): trainer -> app ----

    /// <param name="Unknown1">Field 5, meaning unknown.</param>
    /// <param name="Unknown2">Field 6, meaning unknown.</param>
    public sealed record RidingData(uint PowerWatts, uint CadenceRpm, double SpeedKmh, uint HeartRateBpm, uint? Unknown1 = null, uint? Unknown2 = null);

    public static byte[] EncodeRidingData(RidingData d)
    {
        var w = new Protobuf.Writer().Raw(RidingDataType)
            .UInt(1, d.PowerWatts)
            .UInt(2, d.CadenceRpm)
            .UInt(3, (ulong)Math.Round(d.SpeedKmh * 100))
            .UInt(4, d.HeartRateBpm);
        if (d.Unknown1 is { } u1) w.UInt(5, u1);
        if (d.Unknown2 is { } u2) w.UInt(6, u2);
        return w.ToArray();
    }

    public static bool TryDecodeRidingData(ReadOnlySpan<byte> data, out RidingData result)
    {
        result = null!;
        if (data.Length < 1 || data[0] != RidingDataType || !Protobuf.TryParse(data[1..], out var fields)) return false;
        uint U(int n) => (uint)(fields.FirstOrDefault(f => f.Number == n && f.WireType == 0).Varint);
        uint? O(int n) => fields.Any(f => f.Number == n) ? U(n) : null;
        result = new RidingData(U(1), U(2), U(3) / 100.0, U(4), O(5), O(6));
        return true;
    }

    // ---- HubCommand (0x04): app -> trainer ----

    /// <param name="WindMps">Field 1, sint32, m/s × 100. Zwift always sends 0.</param>
    /// <param name="InclinePercent">Field 2, sint32, % × 100.</param>
    /// <param name="CWa">Field 3, uint32, × 10000. Zwift always sends 0.51 (note: different scale from FTMS).</param>
    /// <param name="Crr">Field 4, uint32, × 100000. Zwift always sends 0.004.</param>
    public sealed record SimulationParam(double InclinePercent, double WindMps = 0, double CWa = 0.51, double Crr = 0.004);

    /// <param name="GearRatio">Field 2, uint32, ratio × 10000 (chainring / cog).</param>
    /// <param name="BikeWeightKg">Field 4, uint32, kg × 100.</param>
    /// <param name="RiderWeightKg">Field 5, uint32, kg × 100.</param>
    public sealed record PhysicalParam(double? GearRatio = null, double? BikeWeightKg = null, double? RiderWeightKg = null);

    /// <param name="PowerTargetWatts">Field 3: ERG target.</param>
    /// <param name="Simulation">Field 4: SIM mode parameters.</param>
    /// <param name="Physical">Field 5: virtual gear ratio and weights.</param>
    public sealed record HubCommand(uint? PowerTargetWatts = null, SimulationParam? Simulation = null, PhysicalParam? Physical = null);

    public static byte[] EncodeCommand(HubCommand c)
    {
        var w = new Protobuf.Writer().Raw(CommandType);
        if (c.PowerTargetWatts is { } p) w.UInt(3, p);
        if (c.Simulation is { } s)
        {
            w.Message(4, new Protobuf.Writer()
                .SInt(1, (int)Math.Round(s.WindMps * 100))
                .SInt(2, (int)Math.Round(s.InclinePercent * 100))
                .UInt(3, (ulong)Math.Round(s.CWa * 10000))
                .UInt(4, (ulong)Math.Round(s.Crr * 100000)));
        }
        if (c.Physical is { } ph)
        {
            var inner = new Protobuf.Writer();
            if (ph.GearRatio is { } g) inner.UInt(2, (ulong)Math.Round(g * 10000));
            if (ph.BikeWeightKg is { } b) inner.UInt(4, (ulong)Math.Round(b * 100));
            if (ph.RiderWeightKg is { } r) inner.UInt(5, (ulong)Math.Round(r * 100));
            w.Message(5, inner);
        }
        return w.ToArray();
    }

    public static byte[] EncodeGearRatio(double ratio) => EncodeCommand(new HubCommand(Physical: new PhysicalParam(GearRatio: ratio)));

    public static bool TryDecodeCommand(ReadOnlySpan<byte> data, out HubCommand command)
    {
        command = null!;
        if (data.Length < 1 || data[0] != CommandType || !Protobuf.TryParse(data[1..], out var fields)) return false;

        uint? power = null; SimulationParam? sim = null; PhysicalParam? phys = null;
        foreach (var f in fields)
        {
            switch (f.Number)
            {
                case 3 when f.WireType == 0:
                    power = (uint)f.Varint;
                    break;
                case 4 when f.WireType == 2 && Protobuf.TryParse(f.Bytes, out var s):
                    sim = new SimulationParam(
                        InclinePercent: Get(s, 2)?.SInt / 100.0 ?? 0,
                        WindMps: Get(s, 1)?.SInt / 100.0 ?? 0,
                        CWa: Get(s, 3)?.Varint / 10000.0 ?? 0,
                        Crr: Get(s, 4)?.Varint / 100000.0 ?? 0);
                    break;
                case 5 when f.WireType == 2 && Protobuf.TryParse(f.Bytes, out var p):
                    phys = new PhysicalParam(
                        GearRatio: Get(p, 2)?.Varint / 10000.0,
                        BikeWeightKg: Get(p, 4)?.Varint / 100.0,
                        RiderWeightKg: Get(p, 5)?.Varint / 100.0);
                    break;
            }
        }
        command = new HubCommand(power, sim, phys);
        return true;

        static Protobuf.Field? Get(List<Protobuf.Field> fs, int n) =>
            fs.Where(x => x.Number == n && x.WireType == 0).Select(x => (Protobuf.Field?)x).FirstOrDefault();
    }
}
