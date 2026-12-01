using System.Diagnostics;
using System.Text.Json;
using ZwiftKit;
using ZwiftKit.Simulation;

// Usage:
//   dotnet run --project demo/ZwiftKit.Demo                 interactive, real time
//   dotnet run --project demo/ZwiftKit.Demo -- --script     scripted ride, NDJSON to stdout
//   ... --raw         (with --script) also include raw BLE notifications
//   ... --encrypted   encrypt the Zwift Play channel (ECDH + AES-CCM), like the Zwift app
//   ... --ftms        control ERG/SIM over FTMS instead of the Zwift trainer protocol

bool script = args.Contains("--script");
bool raw = args.Contains("--raw");

var world = new SimulatedWorld(new SimulationOptions
{
    PowerNoisePercent = script ? 0 : 1.5,
    PlayEncryption = args.Contains("--encrypted"),
    TrainerProtocol = args.Contains("--ftms") ? TrainerControlProtocol.Ftms : TrainerControlProtocol.ZwiftHub,
});

// ---- This is the only place that knows the devices are simulated. ----
// When you have hardware, replace these two lines with your BLE implementations.
ITrainer trainer = world.Trainer;
IPlayControllers controllers = world.Controllers;
// ----------------------------------------------------------------------

using var session = new RideSession(trainer, controllers);
await session.StartAsync();

if (script) await RunScriptAsync();
else await RunInteractiveAsync();

async Task RunScriptAsync()
{
    var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    void Emit(string type, double t, object data) =>
        Console.WriteLine(JsonSerializer.Serialize(new { t = Math.Round(t, 3), type, data }, json));

    session.TrainerData += (_, s) => Emit("trainer", s.Timestamp.TotalSeconds,
        new { speedKmh = Math.Round(s.SpeedKmh, 2), s.CadenceRpm, s.PowerWatts, gear = session.Gearbox.Gear, mode = session.Mode.ToString() });
    session.GearChanged += (_, g) => Emit("gear", g.Timestamp.TotalSeconds, g);
    session.ButtonChanged += (_, b) => Emit("button", b.Timestamp.TotalSeconds, new { side = b.Side.ToString(), button = b.Button.ToString(), b.Pressed });
    session.PaddleChanged += (_, p) => Emit("paddle", p.Timestamp.TotalSeconds, new { side = p.Side.ToString(), p.Value, p.Brake });
    if (raw)
    {
        void Raw(object? _, RawNotification n) => Emit("raw", n.Timestamp.TotalSeconds,
            new { device = n.Device, characteristic = ZwiftKit.Protocol.BleUuids.Name(n.Characteristic), hex = Convert.ToHexString(n.Data) });
        trainer.RawNotificationReceived += Raw;
        controllers.RawNotificationReceived += Raw;
    }

    await Scenario.Default().RunAsync(world, session, 120, (t, label) => Emit("scenario", t, new { label }));
}

async Task RunInteractiveAsync()
{
    if (Console.IsInputRedirected)
    {
        Console.Error.WriteLine("Interactive mode needs a real console. Use --script for piped output.");
        return;
    }

    var log = new Queue<string>();
    void Log(string s) { log.Enqueue(s); while (log.Count > 12) log.Dequeue(); }

    session.GearChanged += (_, g) => Log($"{g.Timestamp:mm\\:ss\\.f}  GEAR {g.PreviousGear} -> {g.Gear} (ratio {g.Ratio:0.00}){(g.AppliedToTrainer ? "" : "  [ERG: not applied]")}");
    session.ButtonChanged += (_, b) => Log($"{b.Timestamp:mm\\:ss\\.f}  {b.Side,-5} {b.Button,-5} {(b.Pressed ? "pressed" : "released")}");
    session.PaddleChanged += (_, p) => Log($"{p.Timestamp:mm\\:ss\\.f}  {p.Side,-5} paddle {p.Value}");
    session.Error += (_, e) => Log($"ERROR {e.Message}");

    var play = world.Controllers;
    var rider = world.Rider;
    Console.CursorVisible = false;
    Console.Clear();

    var clock = Stopwatch.StartNew();
    double lastRender = -1;
    while (true)
    {
        while (Console.KeyAvailable)
        {
            var k = Console.ReadKey(intercept: true);
            switch (k.Key)
            {
                case ConsoleKey.Escape: Console.CursorVisible = true; Console.Clear(); return;
                case ConsoleKey.LeftArrow: play.Click(PlaySide.Left, PlayButton.Shift); break;
                case ConsoleKey.RightArrow: play.Click(PlaySide.Right, PlayButton.Shift); break;
                case ConsoleKey.W: play.Click(PlaySide.Left, PlayButton.Up); break;
                case ConsoleKey.A: play.Click(PlaySide.Left, PlayButton.Left); break;
                case ConsoleKey.S: play.Click(PlaySide.Left, PlayButton.Down); break;
                case ConsoleKey.D: play.Click(PlaySide.Left, PlayButton.Right); break;
                case ConsoleKey.I: play.Click(PlaySide.Right, PlayButton.Y); break;
                case ConsoleKey.J: play.Click(PlaySide.Right, PlayButton.Z); break;
                case ConsoleKey.K: play.Click(PlaySide.Right, PlayButton.B); break;
                case ConsoleKey.L: play.Click(PlaySide.Right, PlayButton.A); break;
                case ConsoleKey.Q: play.Click(PlaySide.Left, PlayButton.On); break;
                case ConsoleKey.O: play.Click(PlaySide.Right, PlayButton.On); break;
                case ConsoleKey.Z: play.PullPaddle(PlaySide.Left); break;
                case ConsoleKey.X: play.PullPaddle(PlaySide.Right); break;
                case ConsoleKey.C: play.SqueezeBrake(PlaySide.Left); break;
                case ConsoleKey.V: play.SqueezeBrake(PlaySide.Right); break;
                case ConsoleKey.UpArrow: await session.SetGradeAsync(session.Simulation.GradePercent + 1); break;
                case ConsoleKey.DownArrow: await session.SetGradeAsync(session.Simulation.GradePercent - 1); break;
                case ConsoleKey.OemPlus or ConsoleKey.Add: rider.TargetCadenceRpm += 5; rider.TargetPowerWatts += 10; break;
                case ConsoleKey.OemMinus or ConsoleKey.Subtract: rider.TargetCadenceRpm -= 5; rider.TargetPowerWatts -= 10; break;
                case ConsoleKey.P: rider.IsPedaling = !rider.IsPedaling; break;
                case ConsoleKey.R: rider.Behavior = rider.Behavior == RiderBehavior.HoldCadence ? RiderBehavior.HoldPower : RiderBehavior.HoldCadence; break;
                case ConsoleKey.E:
                    if (session.Mode == TrainerMode.Erg) await session.SetGradeAsync(session.Simulation.GradePercent);
                    else await session.SetErgAsync(session.ErgTargetWatts > 0 ? session.ErgTargetWatts : 200);
                    break;
                case ConsoleKey.Oem4: if (session.Mode == TrainerMode.Erg) await session.SetErgAsync(session.ErgTargetWatts - 10); break; // [
                case ConsoleKey.Oem6: if (session.Mode == TrainerMode.Erg) await session.SetErgAsync(session.ErgTargetWatts + 10); break; // ]
            }
        }

        world.Advance(clock.Elapsed.TotalSeconds - world.TimeSeconds);

        if (world.TimeSeconds - lastRender >= 0.25)
        {
            lastRender = world.TimeSeconds;
            Render(log);
        }
        await Task.Delay(20);
    }
}

void Render(IEnumerable<string> log)
{
    var s = session.Latest;
    var gb = session.Gearbox;
    string bar = new string('#', gb.Gear) + new string('.', gb.GearCount - gb.Gear);
    string mode = session.Mode == TrainerMode.Erg ? $"ERG {session.ErgTargetWatts:0} W" : $"SIM {session.Simulation.GradePercent:+0.0;-0.0;0.0}%";
    string riderTxt = !world.Rider.IsPedaling ? "coasting"
        : world.Rider.Behavior == RiderBehavior.HoldCadence ? $"holds {world.Rider.TargetCadenceRpm:0} rpm" : $"holds {world.Rider.TargetPowerWatts:0} W";

    var lines = new List<string>
    {
        "ZwiftKit simulator — Kickr Core + Zwift Cog + Zwift Play       (Esc to quit)",
        $"  Trainer via {world.Options.TrainerProtocol}   Zwift Play {(world.Options.PlayEncryption ? "encrypted (ECDH + AES-CCM)" : "plaintext")}",
        "",
        $"  Time   {world.Time:mm\\:ss}       Mode  {mode}      Rider  {riderTxt}",
        $"  Power  {s?.PowerWatts,4} W     Cadence {s?.CadenceRpm,5:0.0} rpm     Speed {s?.SpeedKmh,5:0.0} km/h",
        $"  Gear   {gb.Gear,2}/{gb.GearCount}  [{bar}]  ratio {gb.Ratio:0.00}",
        "",
        "  Shift  <- easier (L shift)   -> harder (R shift)",
        "  Left   W/A/S/D d-pad   Q on   Z tilt  C brake     Right  I=Y J=Z K=B L=A   O on   X tilt  V brake",
        "  Road   Up/Down grade   E toggle ERG   [ ] ERG watts",
        "  Rider  +/- cadence (or watts)   R hold cadence/power   P pedal/coast",
        "",
        "  Events:",
    };
    lines.AddRange(log.Select(l => "    " + l));
    while (lines.Count < 26) lines.Add("");

    int width = Math.Max(20, Console.WindowWidth - 1);
    Console.SetCursorPosition(0, 0);
    foreach (var l in lines) Console.WriteLine(l.Length > width ? l[..width] : l.PadRight(width));
}
