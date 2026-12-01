using System.Security.Cryptography;
using ZwiftKit.Protocol;
using ZwiftKit.Simulation;

namespace ZwiftKit.Tests;

public class ZwiftHubProtocolTests
{
    [Fact]
    public void Decodes_riding_data_example_from_makinolo()
    {
        var bytes = Convert.FromHexString("0308BE01105018BD06200028E2BA01308BEB01");
        Assert.True(ZwiftHubProtocol.TryDecodeRidingData(bytes, out var d));
        Assert.Equal((190u, 80u, 8.29, 0u), (d.PowerWatts, d.CadenceRpm, d.SpeedKmh, d.HeartRateBpm));
        Assert.Equal(23906u, d.Unknown1);
        Assert.Equal(30091u, d.Unknown2);
    }

    [Fact]
    public void Decodes_physical_param_example_from_makinolo()
    {
        var bytes = Convert.FromHexString("042A08100020810528C43B");
        Assert.True(ZwiftHubProtocol.TryDecodeCommand(bytes, out var c));
        Assert.Equal(0, c.Physical!.GearRatio);
        Assert.Equal(6.41, c.Physical.BikeWeightKg);
        Assert.Equal(76.2, c.Physical.RiderWeightKg);
        Assert.Null(c.PowerTargetWatts);
        Assert.Null(c.Simulation);
    }

    [Fact]
    public void Encodes_gear_ratio_as_ratio_times_10000()
    {
        // 0x04, field 5 (len 3) { field 2 = 7500 }
        Assert.Equal("042A0310CC3A", Convert.ToHexString(ZwiftHubProtocol.EncodeGearRatio(0.75)));
    }

    [Fact]
    public void Commands_round_trip()
    {
        var cmd = new ZwiftHubProtocol.HubCommand(
            PowerTargetWatts: 250,
            Simulation: new(InclinePercent: -4.25, WindMps: 1.5, CWa: 0.51, Crr: 0.004),
            Physical: new(GearRatio: 3.24, BikeWeightKg: 9, RiderWeightKg: 75.5));
        Assert.True(ZwiftHubProtocol.TryDecodeCommand(ZwiftHubProtocol.EncodeCommand(cmd), out var back));
        Assert.Equal(cmd, back);
    }

    [Fact]
    public void Riding_data_round_trips()
    {
        var d = new ZwiftHubProtocol.RidingData(312, 94, 36.42, 151);
        Assert.True(ZwiftHubProtocol.TryDecodeRidingData(ZwiftHubProtocol.EncodeRidingData(d), out var back));
        Assert.Equal(d, back);
    }
}

public class ZwiftPlayCryptoTests
{
    [Fact]
    public void Ecdh_secret_matches_on_both_sides_and_agrees_with_dotnet()
    {
        using var app = new P256KeyPair();
        using var device = new P256KeyPair();

        var s1 = app.DeriveSharedSecret(device.PublicKey64);
        var s2 = device.DeriveSharedSecret(app.PublicKey64);
        Assert.Equal(s1, s2);

        // .NET's built-in ECDH returns SHA-256(raw secret); check our raw secret against it.
        var dotnet = app.Ecdh.DeriveKeyFromHash(device.Ecdh.PublicKey, HashAlgorithmName.SHA256);
        Assert.Equal(dotnet, SHA256.HashData(s1));
    }

    [Fact]
    public void Rejects_public_key_not_on_the_curve()
    {
        using var k = new P256KeyPair();
        var bad = (byte[])k.PublicKey64.Clone();
        bad[63] ^= 1;
        Assert.Throws<CryptographicException>(() => k.DeriveSharedSecret(bad));
    }

    [Fact]
    public void Packets_are_counter_ciphertext_tag_and_tampering_is_detected()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var prefix = RandomNumberGenerator.GetBytes(4);
        using var sender = new ZwiftPlayCipher(key, prefix);
        using var receiver = new ZwiftPlayCipher(key, prefix);
        var plaintext = ZwiftPlayProtocol.Encode(new(PlaySide.Right, new HashSet<PlayButton> { PlayButton.A }, 0, 0));

        var p0 = sender.Encrypt(plaintext);
        var p1 = sender.Encrypt(plaintext);

        Assert.Equal(4 + plaintext.Length + 4, p0.Length);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, p0[..4]);
        Assert.Equal(new byte[] { 1, 0, 0, 0 }, p1[..4]);
        Assert.NotEqual(p0[4..], p1[4..]); // different nonce => different ciphertext

        Assert.True(receiver.TryDecrypt(p1, out var back));
        Assert.Equal(plaintext, back);

        p1[6] ^= 0xFF;
        Assert.False(receiver.TryDecrypt(p1, out _));
    }

    [Fact]
    public void Hello_messages_have_the_documented_layout()
    {
        using var k = new P256KeyPair();
        var hello = ZwiftPlayCrypto.CreateHello(ZwiftPlayCrypto.AppHelloHeader, k.PublicKey64);
        Assert.Equal("52696465 4F6E0102".Replace(" ", ""), Convert.ToHexString(hello[..8]));
        Assert.Equal(8 + 64, hello.Length);
        Assert.True(ZwiftPlayCrypto.TryParseHello(hello, out var header, out var pub));
        Assert.Equal(new byte[] { 1, 2 }, header);
        Assert.Equal(k.PublicKey64, pub);
    }
}

public class ProtocolModeSimulationTests
{
    [Fact]
    public void Encrypted_zwift_play_session_delivers_buttons_and_hides_plaintext_on_the_wire()
    {
        var world = new SimulatedWorld(new SimulationOptions { PlayEncryption = true });
        using var session = new RideSession(world.Trainer, world.Controllers);
        var raw = new List<RawNotification>();
        var buttons = new List<PlayButtonEvent>();
        world.Controllers.RawNotificationReceived += (_, n) => raw.Add(n);
        session.ButtonChanged += (_, b) => buttons.Add(b);
        session.StartAsync().Wait();

        world.Controllers.Click(PlaySide.Right, PlayButton.Shift);
        world.Advance(1);

        Assert.True(world.Controllers.Connection(PlaySide.Right).Encrypted);
        Assert.Equal(13, session.Gearbox.Gear);
        Assert.Equal(2, buttons.Count);

        // Handshake reply carries the device public key; async packets are counter‖ciphertext‖tag.
        var handshake = raw.First(n => n.Characteristic == BleUuids.ZwiftSyncTx);
        Assert.Equal(8 + 64, handshake.Data.Length);
        var keypad = raw.Where(n => n.Characteristic == BleUuids.ZwiftAsyncNotify && n.Data.Length > 9).ToList();
        Assert.Equal(2, keypad.Count);
        Assert.All(keypad, p => Assert.NotEqual(ZwiftPlayProtocol.KeyPadStatusType, p.Data[4]));
    }

    [Fact]
    public void Plain_session_sends_bare_RideOn_and_idle_heartbeats()
    {
        var world = new SimulatedWorld();
        var raw = new List<RawNotification>();
        world.Controllers.RawNotificationReceived += (_, n) => raw.Add(n);
        world.Advance(3);

        Assert.Equal("RideOn\u0001\u0004", System.Text.Encoding.ASCII.GetString(raw.First().Data));
        Assert.Equal(6, raw.Count(n => n.Data.SequenceEqual(ZwiftPlayProtocol.Idle))); // 3 s × 2 controllers
    }

    [Fact]
    public void Trainer_is_driven_over_the_zwift_protocol_by_default()
    {
        var world = new SimulatedWorld();
        using var session = new RideSession(world.Trainer, world.Controllers);
        var raw = new List<RawNotification>();
        world.Trainer.RawNotificationReceived += (_, n) => raw.Add(n);
        session.StartAsync().Wait();
        session.SetGradeAsync(4).Wait();
        session.ShiftUpAsync().Wait();
        world.Advance(1);

        Assert.True(world.Trainer.HubConnected);
        Assert.Equal(4, world.Trainer.Simulation.GradePercent);
        Assert.Equal(2.61, world.Trainer.VirtualGearRatio);
        Assert.Contains(raw, n => n.Characteristic == BleUuids.ZwiftSyncTx && ZwiftHubProtocol.IsRideOn(n.Data));
        Assert.Contains(raw, n => n.Characteristic == BleUuids.ZwiftAsyncNotify && n.Data[0] == ZwiftHubProtocol.RidingDataType);
        Assert.NotNull(session.Latest);
    }

    [Fact]
    public void Ftms_mode_still_works_and_gear_still_uses_zwift_protocol()
    {
        var world = new SimulatedWorld(new SimulationOptions { TrainerProtocol = TrainerControlProtocol.Ftms });
        using var session = new RideSession(world.Trainer, world.Controllers);
        session.StartAsync().Wait();
        session.SetErgAsync(220).Wait();
        world.Advance(20);

        Assert.Equal(220, session.Latest!.PowerWatts);
        Assert.True(world.Trainer.HubConnected); // opened for the gear ratio
    }

    [Fact]
    public void Paddle_squeeze_is_reported_as_brake()
    {
        var world = new SimulatedWorld();
        var paddles = new List<PlayPaddleEvent>();
        world.Controllers.PaddleChanged += (_, p) => paddles.Add(p);
        world.Controllers.SqueezeBrake(PlaySide.Left, 100, holdSeconds: 0.3);
        world.Advance(1);

        Assert.Equal(new[] { (0, 100), (0, 0) }, paddles.Select(p => (p.Value, p.Brake)));
    }
}
