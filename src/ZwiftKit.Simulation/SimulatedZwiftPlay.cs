using ZwiftKit.Protocol;

namespace ZwiftKit.Simulation;

/// <summary>
/// A simulated pair of Zwift Play controllers. Call Press/Release/Click/SetPaddle/SetBrake to
/// act as the rider's hands.
///
/// Each controller is simulated at the byte level: the app side is a real
/// <see cref="ZwiftPlayConnection"/> (the class a BLE implementation would use) that does the
/// "RideOn" handshake — with ECDH + AES-CCM when <see cref="SimulationOptions.PlayEncryption"/>
/// is on — and the device side answers, encrypts keypad messages and sends the 0x15 idle
/// heartbeat once per second.
/// </summary>
public sealed class SimulatedZwiftPlay : IPlayControllers
{
    const double IdleIntervalSeconds = 1.0;

    readonly SimulatedWorld _world;
    readonly PlayStatusTracker _tracker = new();
    readonly Dictionary<PlaySide, Controller> _controllers = new();
    readonly List<(double At, Action Action)> _scheduled = new();
    double _nextIdleAt = IdleIntervalSeconds;

    internal SimulatedZwiftPlay(SimulatedWorld world)
    {
        _world = world;
        _tracker.ButtonChanged += (_, e) => ButtonChanged?.Invoke(this, e);
        _tracker.PaddleChanged += (_, e) => PaddleChanged?.Invoke(this, e);
        foreach (var side in new[] { PlaySide.Left, PlaySide.Right })
            _controllers[side] = new Controller(this, side);
    }

    public event EventHandler<PlayButtonEvent>? ButtonChanged;
    public event EventHandler<PlayPaddleEvent>? PaddleChanged;
    public event EventHandler<RawNotification>? RawNotificationReceived;

    public static string DeviceName(PlaySide side) => $"Zwift Play {side} (sim)";

    /// <summary>The app-side connection for one controller (exposes handshake/encryption state).</summary>
    public ZwiftPlayConnection Connection(PlaySide side) => _controllers[side].Connection;

    public void Press(PlaySide side, PlayButton button)
    {
        if (!ZwiftPlayProtocol.IsSupported(side, button))
            throw new ArgumentException($"The {side} Zwift Play controller has no {button} button.");
        var c = _controllers[side];
        if (c.Pressed.Add(button)) c.SendStatus();
    }

    public void Release(PlaySide side, PlayButton button)
    {
        var c = _controllers[side];
        if (c.Pressed.Remove(button)) c.SendStatus();
    }

    /// <summary>Press now, release after <paramref name="holdSeconds"/> of simulated time.</summary>
    public void Click(PlaySide side, PlayButton button, double holdSeconds = 0.12)
    {
        Press(side, button);
        Schedule(holdSeconds, () => Release(side, button));
    }

    /// <summary>Paddle tilt 0..100.</summary>
    public void SetPaddle(PlaySide side, int value)
    {
        var c = _controllers[side];
        value = Math.Clamp(value, 0, 100);
        if (c.Tilt == value) return;
        c.Tilt = value;
        c.SendStatus();
    }

    /// <summary>Paddle squeeze ("brake") 0..100.</summary>
    public void SetBrake(PlaySide side, int value)
    {
        var c = _controllers[side];
        value = Math.Clamp(value, 0, 100);
        if (c.Brake == value) return;
        c.Brake = value;
        c.SendStatus();
    }

    /// <summary>Tilt the paddle to <paramref name="value"/> and let go after <paramref name="holdSeconds"/>.</summary>
    public void PullPaddle(PlaySide side, int value = 100, double holdSeconds = 0.5)
    {
        SetPaddle(side, value);
        Schedule(holdSeconds, () => SetPaddle(side, 0));
    }

    /// <summary>Squeeze the paddle to <paramref name="value"/> and let go after <paramref name="holdSeconds"/>.</summary>
    public void SqueezeBrake(PlaySide side, int value = 100, double holdSeconds = 0.5)
    {
        SetBrake(side, value);
        Schedule(holdSeconds, () => SetBrake(side, 0));
    }

    void Schedule(double delay, Action action) => _scheduled.Add((_world.TimeSeconds + delay, action));

    internal void RunDue(double now)
    {
        foreach (var c in _controllers.Values) c.EnsureConnected();

        for (int i = 0; i < _scheduled.Count; i++)
        {
            if (_scheduled[i].At > now + 1e-9) continue;
            var a = _scheduled[i].Action;
            _scheduled.RemoveAt(i--);
            a();
        }

        while (now >= _nextIdleAt - 1e-9)
        {
            _nextIdleAt += IdleIntervalSeconds;
            foreach (var c in _controllers.Values) c.SendAsync(ZwiftPlayProtocol.Idle);
        }
    }

    /// <summary>One physical controller: device-side protocol state plus the app-side connection to it.</summary>
    sealed class Controller
    {
        readonly SimulatedZwiftPlay _owner;
        readonly PlaySide _side;
        P256KeyPair? _deviceKeys;
        ZwiftPlayCipher? _deviceCipher;

        public Controller(SimulatedZwiftPlay owner, PlaySide side)
        {
            _owner = owner;
            _side = side;
            var o = owner._world.Options;
            Connection = new ZwiftPlayConnection(owner._tracker, o.PlayEncryption, o.PlayCryptoOptions);
        }

        public ZwiftPlayConnection Connection { get; }
        public HashSet<PlayButton> Pressed { get; } = new();
        public int Tilt { get; set; }
        public int Brake { get; set; }

        public void EnsureConnected()
        {
            if (Connection.IsReady) return;
            var reply = OnSyncRx(Connection.CreateHandshake());           // app writes handshake to SyncRx
            _owner.Raw(_side, BleUuids.ZwiftSyncTx, reply);                 // device indicates reply on SyncTx
            Connection.OnSyncTx(reply);
        }

        /// <summary>Device side of the handshake.</summary>
        byte[] OnSyncRx(byte[] data)
        {
            if (!ZwiftPlayCrypto.TryParseHello(data, out _, out var appPublicKey))
                throw new InvalidOperationException("Expected a RideOn handshake.");

            if (appPublicKey is null) // plain "RideOn": unencrypted session (Play replies with header 01 04)
                return Bytes(ZwiftHubProtocol.RideOn, new byte[] { 0x01, 0x04 });

            _deviceKeys = new P256KeyPair();
            var options = _owner._world.Options.PlayCryptoOptions;
            _deviceCipher = ZwiftPlayCrypto.DeriveCipher(_deviceKeys.DeriveSharedSecret(appPublicKey), _deviceKeys.PublicKey64, appPublicKey, options);
            return ZwiftPlayCrypto.CreateHello(ZwiftPlayCrypto.DeviceHelloHeader, _deviceKeys.PublicKey64);
        }

        public void SendStatus()
        {
            int tilt = _side == PlaySide.Left ? -Tilt : Tilt;
            SendAsync(ZwiftPlayProtocol.Encode(new ZwiftPlayProtocol.KeyPadStatus(_side, new HashSet<PlayButton>(Pressed), tilt, Brake)));
        }

        public void SendAsync(byte[] plaintext)
        {
            EnsureConnected();
            var wire = _deviceCipher?.Encrypt(plaintext) ?? plaintext;
            _owner.Raw(_side, BleUuids.ZwiftAsyncNotify, wire);
            if (!Connection.OnAsync(_owner._world.Time, wire))
                throw new InvalidOperationException("Simulated controller produced a packet the app side could not decrypt.");
        }

        static byte[] Bytes(byte[] a, byte[] b) { var r = new byte[a.Length + b.Length]; a.CopyTo(r, 0); b.CopyTo(r, a.Length); return r; }
    }

    void Raw(PlaySide side, Guid characteristic, byte[] data) =>
        RawNotificationReceived?.Invoke(this, new RawNotification(_world.Time, DeviceName(side), characteristic, data));
}
