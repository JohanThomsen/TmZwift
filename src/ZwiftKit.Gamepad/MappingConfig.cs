using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZwiftKit.Gamepad;

/// <summary>Everything the user can configure. Serialized to JSON.</summary>
public sealed class MappingConfig
{
    public ErgTriggerConfig Erg { get; set; } = new();
    public GameGradeConfig Game { get; set; } = new();
    public PaddleStickConfig Paddles { get; set; } = new();
    public List<ButtonMapping> Buttons { get; set; } = new() { new(PlaySide.Right, PlayButton.A, XButtons.A) };

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZwiftKit", "gamepad-mapping.json");

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static MappingConfig FromJson(string json) => JsonSerializer.Deserialize<MappingConfig>(json, Json) ?? new();

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, ToJson());
    }

    /// <summary>Loads the config, or returns defaults if the file is missing or unreadable.</summary>
    public static MappingConfig LoadOrDefault(string? path = null)
    {
        path ??= DefaultPath;
        try { return File.Exists(path) ? FromJson(File.ReadAllText(path)) : new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }
}

/// <summary>
/// The trainer runs in ERG mode at a target; R2 is 100 % while measured power is no more than
/// <see cref="TolerancePercent"/> below that target (absorbs ERG jitter), otherwise 0 %.
/// One-sided: going above the target never releases R2.
/// </summary>
public sealed class ErgTriggerConfig
{
    /// <summary>When on, the app puts the trainer in ERG mode at the target and drives R2.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>ERG target on flat road (0 % grade).</summary>
    public double TargetWatts { get; set; } = 200;

    /// <summary>
    /// How much the ERG target changes per % of grade (e.g. 10 → 250 W on a 5 % climb with a 200 W target).
    /// 0 = fixed target. Used by <see cref="LinearGradeErgTargetPolicy"/>; plug in another
    /// <see cref="IErgTargetPolicy"/> for different behaviour.
    /// </summary>
    public double WattsPerGradePercent { get; set; }

    /// <summary>R2 is on while power is at most this percentage below the current target.</summary>
    public double TolerancePercent { get; set; } = 10;
}

/// <summary>Road grade from the Trackmania plugin (see <see cref="GameGradeServer"/>).</summary>
public sealed class GameGradeConfig
{
    /// <summary>Listen for the plugin and use its grade instead of the manual grade.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>TCP port on 127.0.0.1; must match the plugin's Port setting.</summary>
    public int Port { get; set; } = GameGradeServer.DefaultPort;
}

/// <summary>Zwift Play paddle tilt → left stick X (left paddle = left, right paddle = right).</summary>
public sealed class PaddleStickConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>Paddle travel (0–100 %) ignored around rest.</summary>
    public int DeadzonePercent { get; set; } = 5;

    /// <summary>Swap left and right.</summary>
    public bool Invert { get; set; }
}

public sealed class ButtonMapping
{
    public ButtonMapping() { }
    public ButtonMapping(PlaySide side, PlayButton button, XButtons target) { Side = side; Button = button; Target = target; }

    public PlaySide Side { get; set; }
    public PlayButton Button { get; set; }
    public XButtons Target { get; set; }
}

/// <summary>Decides the ERG target for the current grade. Swap the implementation for other rules.</summary>
public interface IErgTargetPolicy
{
    double GetTargetWatts(ErgTriggerConfig config, double gradePercent);
}

/// <summary>target = flat target + wattsPerGrade × grade, never below 0.</summary>
public sealed class LinearGradeErgTargetPolicy : IErgTargetPolicy
{
    public static readonly LinearGradeErgTargetPolicy Instance = new();

    public double GetTargetWatts(ErgTriggerConfig config, double gradePercent) =>
        Math.Max(0, config.TargetWatts + config.WattsPerGradePercent * gradePercent);
}
