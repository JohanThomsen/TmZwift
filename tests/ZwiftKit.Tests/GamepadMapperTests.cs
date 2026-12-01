using ZwiftKit.Gamepad;
using ZwiftKit.Simulation;

namespace ZwiftKit.Tests;

public class GamepadMapperTests
{
    sealed class RecordingPad : IVirtualGamepad
    {
        public List<GamepadState> Submitted { get; } = new();
        public string Status => "test";
        public bool IsConnected => true;
        public void Submit(GamepadState state) => Submitted.Add(state);
        public void Dispose() { }
    }

    static (SimulatedWorld world, RideSession session, GamepadMapper mapper, RecordingPad pad) Start(MappingConfig? config = null)
    {
        var world = new SimulatedWorld();
        var session = new RideSession(world.Trainer, world.Controllers);
        session.StartAsync().Wait();
        var pad = new RecordingPad();
        var mapper = new GamepadMapper(session, pad, config ?? new MappingConfig());
        return (world, session, mapper, pad);
    }

    [Fact]
    public void Puts_the_trainer_in_erg_at_the_configured_target()
    {
        var (world, session, mapper, _) = Start(); // default 200 W
        world.Advance(10);

        Assert.Equal(TrainerMode.Erg, session.Mode);
        Assert.Equal(200, world.Trainer.ErgTargetWatts);
        Assert.Equal(200, mapper.LastPowerWatts);
        Assert.Equal(255, mapper.State.RightTrigger);
    }

    [Theory]
    [InlineData(100, 255)] // on target
    [InlineData(91, 255)]  // 182 W, inside -10 %
    [InlineData(109, 255)] // 218 W, above target
    [InlineData(85, 0)]    // 170 W, can't hold the target
    [InlineData(150, 255)] // 300 W, surging above target still counts
    public void R2_is_on_unless_power_falls_short_of_the_erg_target(int riderOutputPercent, int expectedR2)
    {
        var (world, _, mapper, _) = Start();
        world.Rider.ErgOutputPercent = riderOutputPercent;
        world.Advance(10);
        Assert.Equal(expectedR2, mapper.State.RightTrigger);
    }

    [Fact]
    public void Stopping_pedaling_releases_R2()
    {
        var (world, _, mapper, _) = Start();
        world.Advance(10);
        world.Rider.IsPedaling = false;
        world.Advance(1);
        Assert.Equal(0, mapper.State.RightTrigger);
    }

    [Fact]
    public void Erg_target_scales_with_grade_and_is_sent_to_the_trainer()
    {
        var config = new MappingConfig();
        config.Erg.WattsPerGradePercent = 20; // 200 W flat → 300 W at 5 %
        var (world, _, mapper, _) = Start(config);
        world.Advance(10);

        mapper.GradePercent = 5;
        Assert.Equal(300, mapper.ErgTargetWatts);
        Assert.Equal(300, world.Trainer.ErgTargetWatts);
        Assert.Equal(270.0, mapper.R2OnAtWatts);

        world.Advance(10);
        Assert.Equal(300, mapper.LastPowerWatts);
        Assert.Equal(255, mapper.State.RightTrigger);

        mapper.GradePercent = -20; // target can't go below 0
        Assert.Equal(0, mapper.ErgTargetWatts);
    }

    [Fact]
    public void Disabling_erg_mapping_returns_trainer_to_sim_and_releases_R2()
    {
        var (world, session, mapper, _) = Start();
        world.Advance(10);
        mapper.GradePercent = 3;

        mapper.Config.Erg.Enabled = false;
        mapper.Refresh();

        Assert.Equal(TrainerMode.Sim, session.Mode);
        Assert.Equal(3, world.Trainer.Simulation.GradePercent);
        Assert.Equal(0, mapper.State.RightTrigger);
    }

    [Fact]
    public void Custom_target_policy_can_replace_the_linear_one()
    {
        var (world, _, mapper, _) = Start();
        mapper.TargetPolicy = new FixedPolicy(275);
        world.Advance(10);
        Assert.Equal(275, world.Trainer.ErgTargetWatts);
        Assert.Equal(255, mapper.State.RightTrigger);
    }

    sealed class FixedPolicy : IErgTargetPolicy
    {
        readonly double _w;
        public FixedPolicy(double w) => _w = w;
        public double GetTargetWatts(ErgTriggerConfig config, double gradePercent) => _w;
    }

    [Fact]
    public void Paddles_drive_left_stick_x_with_deadzone()
    {
        var config = new MappingConfig();
        config.Paddles.DeadzonePercent = 10;
        var (world, _, mapper, _) = Start(config);

        world.Controllers.SetPaddle(PlaySide.Right, 100);
        Assert.Equal(short.MaxValue, mapper.State.LeftThumbX);

        world.Controllers.SetPaddle(PlaySide.Right, 0);
        world.Controllers.SetPaddle(PlaySide.Left, 55); // (55-10)/90 = 50 %
        Assert.InRange(mapper.State.LeftThumbX, (short)-16385, (short)-16382);

        world.Controllers.SetPaddle(PlaySide.Left, 8); // inside deadzone
        Assert.Equal(0, mapper.State.LeftThumbX);

        config.Paddles.Invert = true;
        world.Controllers.SetPaddle(PlaySide.Left, 100);
        Assert.Equal(short.MaxValue, mapper.State.LeftThumbX);
    }

    [Fact]
    public void Play_A_maps_to_Xbox_A_and_shift_buttons_still_shift()
    {
        var (world, session, mapper, _) = Start();

        world.Controllers.Press(PlaySide.Right, PlayButton.A);
        Assert.Equal(XButtons.A, mapper.State.Buttons);
        world.Controllers.Release(PlaySide.Right, PlayButton.A);
        Assert.Equal(XButtons.None, mapper.State.Buttons);

        world.Controllers.Click(PlaySide.Right, PlayButton.Shift);
        world.Advance(0.5);
        Assert.Equal(13, session.Gearbox.Gear);
        Assert.Equal(XButtons.None, mapper.State.Buttons); // shift isn't mapped to a gamepad button
    }

    [Fact]
    public void Disposing_returns_the_pad_to_neutral()
    {
        var (world, _, mapper, pad) = Start();
        world.Advance(10);
        world.Controllers.Press(PlaySide.Right, PlayButton.A);
        mapper.Dispose();
        Assert.Equal(GamepadState.Neutral, pad.Submitted[^1]);
    }

    [Fact]
    public void Config_round_trips_through_json()
    {
        var c = new MappingConfig();
        c.Erg.TargetWatts = 220;
        c.Erg.WattsPerGradePercent = 12.5;
        c.Paddles.Invert = true;
        c.Buttons.Add(new ButtonMapping(PlaySide.Left, PlayButton.Up, XButtons.DPadUp));

        var back = MappingConfig.FromJson(c.ToJson());
        Assert.Equal(220, back.Erg.TargetWatts);
        Assert.Equal(12.5, back.Erg.WattsPerGradePercent);
        Assert.True(back.Paddles.Invert);
        Assert.Equal(new[] { XButtons.A, XButtons.DPadUp }, back.Buttons.Select(b => b.Target));
        Assert.Contains("\"Target\": \"DPadUp\"", c.ToJson()); // readable enum names in the file
    }
}
