namespace ZwiftKit.Protocol;

/// <summary>
/// Turns a stream of full keypad-status messages (which is what Zwift Play sends)
/// into individual button press/release and paddle events. Used by both the
/// simulator and a real BLE implementation (via <see cref="ZwiftPlayConnection"/>).
/// </summary>
public sealed class PlayStatusTracker
{
    readonly Dictionary<PlaySide, HashSet<PlayButton>> _pressed = new()
    {
        [PlaySide.Left] = new(), [PlaySide.Right] = new(),
    };
    readonly Dictionary<PlaySide, (int Tilt, int Brake)> _paddle = new() { [PlaySide.Left] = (0, 0), [PlaySide.Right] = (0, 0) };

    public event EventHandler<PlayButtonEvent>? ButtonChanged;
    public event EventHandler<PlayPaddleEvent>? PaddleChanged;

    /// <summary>Feed one plaintext payload. Returns false if it wasn't a keypad status.</summary>
    public bool Process(TimeSpan timestamp, ReadOnlySpan<byte> payload)
    {
        if (!ZwiftPlayProtocol.TryDecode(payload, out var s)) return false;

        var prev = _pressed[s.Side];
        foreach (var b in Enum.GetValues<PlayButton>())
        {
            bool was = prev.Contains(b), now = s.Pressed.Contains(b);
            if (was == now) continue;
            if (now) prev.Add(b); else prev.Remove(b);
            ButtonChanged?.Invoke(this, new PlayButtonEvent(timestamp, s.Side, b, now));
        }

        var paddle = (s.Paddle, s.Brake);
        if (_paddle[s.Side] != paddle)
        {
            _paddle[s.Side] = paddle;
            PaddleChanged?.Invoke(this, new PlayPaddleEvent(timestamp, s.Side, s.Paddle, s.Brake));
        }
        return true;
    }
}
