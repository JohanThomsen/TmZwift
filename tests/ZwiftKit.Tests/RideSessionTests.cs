namespace ZwiftKit.Tests;

public class RideSessionTests
{
    /// <summary>A minimal hand-written ITrainer — proves RideSession doesn't depend on the simulator.</summary>
    sealed class FakeTrainer : ITrainer
    {
        public List<string> Calls { get; } = new();
        public event EventHandler<TrainerSample>? DataReceived { add { } remove { } }
        public event EventHandler<RawNotification>? RawNotificationReceived { add { } remove { } }
        public Task SetErgModeAsync(double w, CancellationToken ct = default) { Calls.Add(FormattableString.Invariant($"erg {w}")); return Task.CompletedTask; }
        public Task SetSimulationAsync(SimulationParameters p, CancellationToken ct = default) { Calls.Add(FormattableString.Invariant($"sim {p.GradePercent}")); return Task.CompletedTask; }
        public Task SetVirtualGearRatioAsync(double r, CancellationToken ct = default) { Calls.Add(FormattableString.Invariant($"ratio {r}")); return Task.CompletedTask; }
    }

    sealed class FakeControllers : IPlayControllers
    {
        public event EventHandler<PlayButtonEvent>? ButtonChanged;
        public event EventHandler<PlayPaddleEvent>? PaddleChanged { add { } remove { } }
        public event EventHandler<RawNotification>? RawNotificationReceived { add { } remove { } }
        public void Raise(PlaySide s, PlayButton b, bool pressed) => ButtonChanged?.Invoke(this, new(TimeSpan.Zero, s, b, pressed));
    }

    [Fact]
    public async Task Shift_buttons_change_gear_and_send_ratio_to_trainer()
    {
        var trainer = new FakeTrainer();
        var play = new FakeControllers();
        using var session = new RideSession(trainer, play);
        await session.StartAsync();

        play.Raise(PlaySide.Right, PlayButton.Shift, pressed: true);
        play.Raise(PlaySide.Right, PlayButton.Shift, pressed: false); // release does nothing
        play.Raise(PlaySide.Right, PlayButton.Shift, pressed: true);
        play.Raise(PlaySide.Left, PlayButton.Shift, pressed: true);
        play.Raise(PlaySide.Right, PlayButton.A, pressed: true); // not a shift button

        Assert.Equal(13, session.Gearbox.Gear);
        Assert.Equal(new[] { "sim 0", "ratio 2.4", "ratio 2.61", "ratio 2.82", "ratio 2.61" }, trainer.Calls);
    }

    [Fact]
    public async Task In_erg_mode_gear_is_tracked_but_not_sent()
    {
        var trainer = new FakeTrainer();
        var play = new FakeControllers();
        using var session = new RideSession(trainer, play);
        var gears = new List<GearChangedEvent>();
        session.GearChanged += (_, g) => gears.Add(g);

        await session.SetErgAsync(250);
        await session.ShiftUpAsync();

        Assert.Equal(new[] { "erg 250" }, trainer.Calls);
        Assert.False(Assert.Single(gears).AppliedToTrainer);

        await session.SetGradeAsync(2); // back to SIM re-applies the current gear
        Assert.Equal("ratio 2.61", trainer.Calls[^1]);
    }

    [Fact]
    public void Gearbox_stops_at_the_ends()
    {
        var g = new VirtualGearbox(startGear: 24);
        Assert.False(g.ShiftUp());
        Assert.Equal(5.49, g.Ratio);
        Assert.True(g.SetGear(1));
        Assert.False(g.ShiftDown());
        Assert.Equal(0.75, g.Ratio);
    }
}
