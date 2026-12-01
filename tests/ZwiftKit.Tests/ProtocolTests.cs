using ZwiftKit.Protocol;

namespace ZwiftKit.Tests;

public class ProtocolTests
{
    [Fact]
    public void IndoorBikeData_encodes_per_spec_and_round_trips()
    {
        var bytes = Ftms.EncodeIndoorBikeData(speedKmh: 34.13, cadenceRpm: 91.5, powerWatts: 250);

        // flags 0x0044 (cadence + power, speed implied), speed 3413, cadence 183, power 250
        Assert.Equal("4400550DB700FA00", Convert.ToHexString(bytes));
        var d = Ftms.DecodeIndoorBikeData(bytes);
        Assert.Equal(34.13, d.SpeedKmh!.Value, 2);
        Assert.Equal(91.5, d.CadenceRpm);
        Assert.Equal(250, d.PowerWatts);
    }

    [Fact]
    public void IndoorBikeData_decoder_skips_optional_fields_it_does_not_use()
    {
        // flags: cadence(2) + total distance(4) + resistance(5) + power(6) + heart rate(9)
        var bytes = Convert.FromHexString("7402" + "E803" + "B400" + "102700" + "0A00" + "2C01" + "8C");
        var d = Ftms.DecodeIndoorBikeData(bytes);
        Assert.Equal(10.0, d.SpeedKmh);
        Assert.Equal(90.0, d.CadenceRpm);
        Assert.Equal(300, d.PowerWatts);
        Assert.Equal(140, d.HeartRateBpm);
    }

    [Fact]
    public void Control_point_commands_round_trip()
    {
        Assert.Equal("05C800", Convert.ToHexString(Ftms.EncodeSetTargetPower(200)));
        var erg = Assert.IsType<Ftms.SetTargetPowerCommand>(Ftms.DecodeControlPoint(Ftms.EncodeSetTargetPower(200)));
        Assert.Equal(200, erg.Watts);

        var sim = new SimulationParameters(GradePercent: -3.5, WindSpeedMps: 1.2, Crr: 0.004, WindResistanceKgPerM: 0.2);
        var cmd = Assert.IsType<Ftms.SetSimulationCommand>(Ftms.DecodeControlPoint(Ftms.EncodeSetIndoorBikeSimulation(sim)));
        Assert.Equal(sim, cmd.Parameters);
    }

    [Fact]
    public void CyclingPower_round_trips_and_computes_cadence_across_rollover()
    {
        var a = new CyclingPower.Measurement(220, 1000, 2048, 65535, 65000);
        var b = new CyclingPower.Measurement(225, 1004, 4096, 1, (ushort)((65000 + 1365) & 0xFFFF)); // 2 revs in 1365/1024 s
        Assert.Equal(a, CyclingPower.Decode(CyclingPower.Encode(a)));
        Assert.Equal(90.0, CyclingPower.CadenceBetween(a, b)!.Value, 1);
    }

    [Theory]
    [InlineData(PlaySide.Left, new[] { PlayButton.Shift, PlayButton.Up }, -100)]
    [InlineData(PlaySide.Right, new[] { PlayButton.A, PlayButton.Y, PlayButton.On }, 57)]
    [InlineData(PlaySide.Right, new PlayButton[0], 0)]
    public void ZwiftPlay_keypad_status_round_trips(PlaySide side, PlayButton[] pressed, int lr)
    {
        var status = new ZwiftPlayProtocol.KeyPadStatus(side, pressed.ToHashSet(), lr, 0);
        var bytes = ZwiftPlayProtocol.Encode(status);

        Assert.True(ZwiftPlayProtocol.TryDecode(bytes, out var decoded));
        Assert.Equal(side, decoded.Side);
        Assert.True(pressed.ToHashSet().SetEquals(decoded.Pressed));
        Assert.Equal(lr, decoded.Tilt);
    }

    [Fact]
    public void ZwiftPlay_idle_right_controller_bytes()
    {
        var bytes = ZwiftPlayProtocol.Encode(new(PlaySide.Right, new HashSet<PlayButton>(), 0, 0));
        // 0x07, then field1=0 (right), fields 2..7 = 1 (released), analogs = 0
        Assert.Equal("07080010011801200128013001380140004800", Convert.ToHexString(bytes));
    }

    [Fact]
    public void Tracker_turns_status_messages_into_press_and_release_events()
    {
        var tracker = new PlayStatusTracker();
        var events = new List<PlayButtonEvent>();
        tracker.ButtonChanged += (_, e) => events.Add(e);

        byte[] Status(params PlayButton[] p) => ZwiftPlayProtocol.Encode(new(PlaySide.Left, p.ToHashSet(), 0, 0));
        tracker.Process(TimeSpan.FromSeconds(1), Status(PlayButton.Shift));
        tracker.Process(TimeSpan.FromSeconds(2), Status(PlayButton.Shift)); // no change => no event
        tracker.Process(TimeSpan.FromSeconds(3), Status());

        Assert.Collection(events,
            e => Assert.Equal((PlayButton.Shift, true), (e.Button, e.Pressed)),
            e => Assert.Equal((PlayButton.Shift, false, TimeSpan.FromSeconds(3)), (e.Button, e.Pressed, e.Timestamp)));
    }
}
