using ZwiftKit.Simulation;

namespace ZwiftKit.Tests;

public class SimulationTests
{
    static (SimulatedWorld world, RideSession session) Start(SimulationOptions? o = null)
    {
        var world = new SimulatedWorld(o);
        var session = new RideSession(world.Trainer, world.Controllers);
        session.StartAsync().GetAwaiter().GetResult();
        return (world, session);
    }

    [Fact]
    public void Rider_settles_at_target_cadence_and_data_arrives_at_4hz()
    {
        var (world, session) = Start();
        var samples = new List<TrainerSample>();
        session.TrainerData += (_, s) => samples.Add(s);

        world.Advance(30);

        Assert.Equal(120, samples.Count);
        Assert.Equal(TimeSpan.FromSeconds(0.25), samples[0].Timestamp);
        Assert.Equal(90, samples[^1].CadenceRpm, 0);
        Assert.InRange(samples[^1].PowerWatts, 100, 140); // ~27 km/h on the flat
    }

    [Fact]
    public void Shifting_up_via_zwift_play_at_constant_cadence_gives_more_speed_and_power()
    {
        var (world, session) = Start();
        world.Advance(30);
        var before = session.Latest!;

        world.Controllers.Click(PlaySide.Right, PlayButton.Shift);
        world.Advance(0.5);
        world.Controllers.Click(PlaySide.Right, PlayButton.Shift);
        world.Advance(30);
        var after = session.Latest!;

        Assert.Equal(14, session.Gearbox.Gear);
        Assert.Equal(90, after.CadenceRpm, 0);
        Assert.True(after.SpeedKmh > before.SpeedKmh + 3);
        Assert.True(after.PowerWatts > before.PowerWatts + 40);
    }

    [Fact]
    public void Shifting_up_at_constant_power_lowers_cadence()
    {
        var (world, session) = Start();
        world.Rider.Behavior = RiderBehavior.HoldPower;
        world.Rider.TargetPowerWatts = 200;
        world.Advance(60);
        var before = session.Latest!;

        for (int i = 0; i < 3; i++) { world.Controllers.Click(PlaySide.Right, PlayButton.Shift); world.Advance(0.3); }
        world.Advance(5);

        Assert.True(session.Latest!.CadenceRpm < before.CadenceRpm * 0.85);
    }

    [Fact]
    public void Climbing_at_the_same_cadence_needs_more_power()
    {
        var (world, session) = Start();
        world.Advance(30);
        int flat = session.Latest!.PowerWatts;

        session.SetGradeAsync(5).GetAwaiter().GetResult();
        world.Advance(30);

        Assert.True(session.Latest!.PowerWatts > flat * 2);
    }

    [Fact]
    public void Erg_mode_holds_power_regardless_of_gear()
    {
        var (world, session) = Start();
        session.SetErgAsync(250).GetAwaiter().GetResult();
        world.Advance(20);
        world.Controllers.Click(PlaySide.Right, PlayButton.Shift);
        world.Advance(10);

        Assert.Equal(250, session.Latest!.PowerWatts);
        Assert.Equal(TrainerMode.Erg, world.Trainer.Mode);
    }

    [Fact]
    public void Coasting_slows_down_with_zero_power_and_cadence()
    {
        var (world, session) = Start();
        world.Advance(30);
        double speed = session.Latest!.SpeedKmh;
        world.Rider.IsPedaling = false;
        world.Advance(10);

        Assert.Equal(0, session.Latest!.PowerWatts);
        Assert.Equal(0, session.Latest.CadenceRpm);
        Assert.True(session.Latest.SpeedKmh < speed - 2);
    }

    [Fact]
    public void Buttons_paddles_and_raw_bytes_flow_through()
    {
        var (world, session) = Start();
        var buttons = new List<PlayButtonEvent>();
        var paddles = new List<PlayPaddleEvent>();
        var raw = new List<RawNotification>();
        session.ButtonChanged += (_, e) => buttons.Add(e);
        session.PaddleChanged += (_, e) => paddles.Add(e);
        world.Controllers.RawNotificationReceived += (_, n) => raw.Add(n);

        world.Controllers.Click(PlaySide.Right, PlayButton.B, holdSeconds: 0.2);
        world.Controllers.PullPaddle(PlaySide.Left, 80, holdSeconds: 0.5);
        world.Advance(1);

        Assert.Equal(new[] { (PlayButton.B, true), (PlayButton.B, false) }, buttons.Select(b => (b.Button, b.Pressed)));
        Assert.Equal(TimeSpan.FromSeconds(0.2), buttons[1].Timestamp);
        Assert.Equal(new[] { 80, 0 }, paddles.Select(p => p.Value));
        Assert.Equal(4, raw.Count(n => n.Data[0] == ZwiftKit.Protocol.ZwiftPlayProtocol.KeyPadStatusType));
        Assert.Throws<ArgumentException>(() => world.Controllers.Press(PlaySide.Left, PlayButton.A));
    }

    [Fact]
    public void Same_seed_gives_identical_noisy_output()
    {
        int[] Run()
        {
            var (world, session) = Start(new SimulationOptions { PowerNoisePercent = 3, Seed = 42 });
            var p = new List<int>();
            session.TrainerData += (_, s) => p.Add(s.PowerWatts);
            world.Advance(10);
            return p.ToArray();
        }
        Assert.Equal(Run(), Run());
    }
}
