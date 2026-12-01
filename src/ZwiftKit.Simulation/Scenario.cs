namespace ZwiftKit.Simulation;

/// <summary>A timeline of rider/app actions to replay deterministically against a simulated world.</summary>
public sealed class Scenario
{
    readonly List<(double At, string Label, Func<SimulatedWorld, RideSession, Task> Action)> _steps = new();

    public Scenario At(double seconds, string label, Action<SimulatedWorld, RideSession> action) =>
        At(seconds, label, (w, s) => { action(w, s); return Task.CompletedTask; });

    public Scenario At(double seconds, string label, Func<SimulatedWorld, RideSession, Task> action)
    {
        _steps.Add((seconds, label, action));
        return this;
    }

    public double Duration => _steps.Count == 0 ? 0 : _steps.Max(s => s.At);

    /// <summary>Runs the scenario; <paramref name="onStep"/> is called with each label as it fires.</summary>
    public async Task RunAsync(SimulatedWorld world, RideSession session, double totalSeconds, Action<double, string>? onStep = null)
    {
        foreach (var step in _steps.OrderBy(s => s.At))
        {
            if (step.At > world.TimeSeconds) world.Advance(step.At - world.TimeSeconds);
            onStep?.Invoke(world.TimeSeconds, step.Label);
            await step.Action(world, session);
        }
        if (totalSeconds > world.TimeSeconds) world.Advance(totalSeconds - world.TimeSeconds);
    }

    /// <summary>~2 minutes: warm-up, shifting via Zwift Play, a climb, buttons/paddles, an ERG block, coasting.</summary>
    public static Scenario Default() => new Scenario()
        .At(0, "Start pedaling at 90 rpm in gear 12 on the flat", (w, _) => { w.Rider.TargetCadenceRpm = 90; w.Rider.IsPedaling = true; })
        .At(15, "Shift up x3 (right shift button)", (w, _) => ClickRepeated(w, PlaySide.Right, PlayButton.Shift, 3))
        .At(30, "Road tilts up to 6%", (_, s) => s.SetGradeAsync(6))
        .At(35, "Shift down x5 (left shift button)", (w, _) => ClickRepeated(w, PlaySide.Left, PlayButton.Shift, 5))
        .At(40, "Rider drops cadence to 75 rpm", (w, _) => w.Rider.TargetCadenceRpm = 75)
        .At(50, "Steer: pull left paddle", (w, _) => w.Controllers.PullPaddle(PlaySide.Left, 100, 1.0))
        .At(51, "Squeeze right paddle (brake)", (w, _) => w.Controllers.SqueezeBrake(PlaySide.Right, 100, 0.6))
        .At(52, "Press A (power-up) and D-pad Up", (w, _) => { w.Controllers.Click(PlaySide.Right, PlayButton.A); w.Controllers.Click(PlaySide.Left, PlayButton.Up); })
        .At(55, "Crest: back to flat, rider holds 200 W instead of cadence", (w, s) => { w.Rider.Behavior = RiderBehavior.HoldPower; w.Rider.TargetPowerWatts = 200; return s.SetGradeAsync(0); })
        .At(65, "Shift up x4 at constant power (cadence drops)", (w, _) => ClickRepeated(w, PlaySide.Right, PlayButton.Shift, 4))
        .At(75, "Workout: ERG 250 W", (_, s) => s.SetErgAsync(250))
        .At(85, "Shift in ERG (tracked, not applied)", (w, _) => ClickRepeated(w, PlaySide.Right, PlayButton.Shift, 2))
        .At(95, "Back to SIM, flat", (w, s) => { w.Rider.Behavior = RiderBehavior.HoldCadence; w.Rider.TargetCadenceRpm = 90; return s.SetGradeAsync(0); })
        .At(105, "Stop pedaling (coast)", (w, _) => w.Rider.IsPedaling = false)
        .At(120, "End", (_, _) => { });

    /// <summary>Several quick clicks, 0.3 s apart, scheduled in simulated time.</summary>
    public static void ClickRepeated(SimulatedWorld w, PlaySide side, PlayButton button, int count)
    {
        for (int i = 0; i < count; i++)
        {
            w.Controllers.Click(side, button);
            if (i < count - 1) w.Advance(0.3);
        }
    }
}
