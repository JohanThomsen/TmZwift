namespace ZwiftKit.Protocol;

/// <summary>
/// Zwift Play controller messages (the plaintext, i.e. after decryption if the session is
/// encrypted — see <see cref="ZwiftPlayCrypto"/> and <see cref="ZwiftPlayConnection"/>).
/// Source: https://www.makinolo.com/blog/2023/10/08/connecting-to-zwift-play-controllers/
///
/// Keypad status = 0x07 followed by a protobuf message:
///   1 pad: 0 = right controller, 1 = left
///   2 Y / Up   3 Z / Left   4 A / Right   5 B / Down   6 On/Off   7 Shift
///       (buttons: 0 = PRESSED, 1 = released)
///   8 paddle tilt, sint32 (zigzag), -100..100 (left negative, right positive)
///   9 paddle squeeze / "brake", sint32 (zigzag), 0..100 (raw byte 0xC8 at maximum)
/// Other message types: 0x15 = idle heartbeat (≈1/s, one byte), 0x19 = battery level.
/// </summary>
public static class ZwiftPlayProtocol
{
    public const byte KeyPadStatusType = 0x07;
    public const byte IdleType = 0x15;
    public const byte BatteryType = 0x19;

    public static readonly byte[] Idle = { IdleType };

    /// <param name="Tilt">Paddle tilt, -100..100.</param>
    /// <param name="Brake">Paddle squeeze, 0..100.</param>
    public sealed record KeyPadStatus(PlaySide Side, IReadOnlySet<PlayButton> Pressed, int Tilt, int Brake)
    {
        /// <summary>Paddle tilt 0..100 regardless of side.</summary>
        public int Paddle => Math.Abs(Tilt);
    }

    public static bool IsSupported(PlaySide side, PlayButton b) => b switch
    {
        PlayButton.Up or PlayButton.Down or PlayButton.Left or PlayButton.Right => side == PlaySide.Left,
        PlayButton.Y or PlayButton.Z or PlayButton.A or PlayButton.B => side == PlaySide.Right,
        _ => true,
    };

    public static byte[] Encode(KeyPadStatus s)
    {
        bool right = s.Side == PlaySide.Right;
        uint Btn(PlayButton b) => s.Pressed.Contains(b) ? 0u : 1u;

        return new Protobuf.Writer().Raw(KeyPadStatusType)
            .UInt(1, right ? 0u : 1u)
            .UInt(2, Btn(right ? PlayButton.Y : PlayButton.Up))
            .UInt(3, Btn(right ? PlayButton.Z : PlayButton.Left))
            .UInt(4, Btn(right ? PlayButton.A : PlayButton.Right))
            .UInt(5, Btn(right ? PlayButton.B : PlayButton.Down))
            .UInt(6, Btn(PlayButton.On))
            .UInt(7, Btn(PlayButton.Shift))
            .SInt(8, s.Tilt)
            .SInt(9, s.Brake)
            .ToArray();
    }

    public static bool TryDecode(ReadOnlySpan<byte> data, out KeyPadStatus status)
    {
        status = null!;
        if (data.Length < 1 || data[0] != KeyPadStatusType || !Protobuf.TryParse(data[1..], out var fields)) return false;

        var f = fields.Where(x => x.WireType == 0).GroupBy(x => x.Number).ToDictionary(g => g.Key, g => g.Last().Varint);
        bool right = f.GetValueOrDefault(1, 1UL) == 0;
        var pressed = new HashSet<PlayButton>();
        void Check(int field, PlayButton b) { if (f.TryGetValue(field, out var v) && v == 0) pressed.Add(b); }
        Check(2, right ? PlayButton.Y : PlayButton.Up);
        Check(3, right ? PlayButton.Z : PlayButton.Left);
        Check(4, right ? PlayButton.A : PlayButton.Right);
        Check(5, right ? PlayButton.B : PlayButton.Down);
        Check(6, PlayButton.On);
        Check(7, PlayButton.Shift);

        status = new KeyPadStatus(right ? PlaySide.Right : PlaySide.Left, pressed,
            Protobuf.UnZigZag(f.GetValueOrDefault(8)), Protobuf.UnZigZag(f.GetValueOrDefault(9)));
        return true;
    }
}
