using System.Buffers.Binary;

namespace ZwiftKit.Protocol;

/// <summary>Cycling Power Measurement (0x2A63) codec with wheel and crank revolution data.</summary>
public static class CyclingPower
{
    const ushort WheelRevPresent = 1 << 4;
    const ushort CrankRevPresent = 1 << 5;

    /// <param name="wheelEventTime">Last wheel event time in 1/2048 s (rolls over).</param>
    /// <param name="crankEventTime">Last crank event time in 1/1024 s (rolls over).</param>
    public sealed record Measurement(int PowerWatts, uint? WheelRevolutions, ushort? WheelEventTime, ushort? CrankRevolutions, ushort? CrankEventTime);

    public static byte[] Encode(Measurement m)
    {
        ushort flags = 0;
        if (m.WheelRevolutions is not null) flags |= WheelRevPresent;
        if (m.CrankRevolutions is not null) flags |= CrankRevPresent;

        var b = new List<byte>(14);
        Span<byte> tmp = stackalloc byte[4];
        BinaryPrimitives.WriteUInt16LittleEndian(tmp, flags); b.AddRange(tmp[..2].ToArray());
        BinaryPrimitives.WriteInt16LittleEndian(tmp, (short)m.PowerWatts); b.AddRange(tmp[..2].ToArray());
        if (m.WheelRevolutions is { } wr)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(tmp, wr); b.AddRange(tmp.ToArray());
            BinaryPrimitives.WriteUInt16LittleEndian(tmp, m.WheelEventTime ?? 0); b.AddRange(tmp[..2].ToArray());
        }
        if (m.CrankRevolutions is { } cr)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(tmp, cr); b.AddRange(tmp[..2].ToArray());
            BinaryPrimitives.WriteUInt16LittleEndian(tmp, m.CrankEventTime ?? 0); b.AddRange(tmp[..2].ToArray());
        }
        return b.ToArray();
    }

    public static Measurement Decode(ReadOnlySpan<byte> d)
    {
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(d);
        int power = BinaryPrimitives.ReadInt16LittleEndian(d[2..]);
        int i = 4;
        // Skip optional fields that precede wheel data (bits 0, 2).
        if ((flags & (1 << 0)) != 0) i += 1; // pedal power balance
        if ((flags & (1 << 2)) != 0) i += 2; // accumulated torque
        uint? wr = null; ushort? wt = null, cr = null, ct = null;
        if ((flags & WheelRevPresent) != 0)
        {
            wr = BinaryPrimitives.ReadUInt32LittleEndian(d[i..]); wt = BinaryPrimitives.ReadUInt16LittleEndian(d[(i + 4)..]); i += 6;
        }
        if ((flags & CrankRevPresent) != 0)
        {
            cr = BinaryPrimitives.ReadUInt16LittleEndian(d[i..]); ct = BinaryPrimitives.ReadUInt16LittleEndian(d[(i + 2)..]);
        }
        return new Measurement(power, wr, wt, cr, ct);
    }

    /// <summary>Cadence from two consecutive measurements (handles 16-bit rollover). Null if no new crank event.</summary>
    public static double? CadenceBetween(Measurement prev, Measurement cur)
    {
        if (prev.CrankRevolutions is not { } r0 || cur.CrankRevolutions is not { } r1) return null;
        int revs = (ushort)(r1 - r0);
        int ticks = (ushort)(cur.CrankEventTime!.Value - prev.CrankEventTime!.Value);
        return ticks == 0 ? null : revs * 60.0 * 1024 / ticks;
    }
}
