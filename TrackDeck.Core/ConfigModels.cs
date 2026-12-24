using System.Text.Json.Serialization;

namespace TrackDeck.Core;

public sealed class ActionConfig
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "none";

    [JsonPropertyName("delta")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Delta { get; set; }

    [JsonPropertyName("target")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Target { get; set; }

    [JsonPropertyName("arguments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; set; }

    [JsonPropertyName("chord")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Chord { get; set; }

    [JsonPropertyName("command")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Command { get; set; }

    [JsonPropertyName("exitActiveBefore")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExitActiveBefore { get; set; }

    [JsonPropertyName("maximizeIfRunning")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MaximizeIfRunning { get; set; }

    public bool ShouldExitAndHideBeforeExecute()
    {
        if (ExitActiveBefore)
            return true;

        if (!string.Equals(Type, "keys", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(Chord))
            return false;

        string normalized = Chord.Replace(" ", "").ToUpperInvariant();
        return normalized is "WIN+SHIFT+S" or "LWIN+SHIFT+S" or "PRINTSCREEN" or "PRTSC" or "WIN+PRINTSCREEN" or "WIN+PRTSC";
    }

    public string Describe()
    {
        return Type.ToLowerInvariant() switch
        {
            "volume" => Delta is >= 0 ? $"Volume +{Delta}%" : $"Volume {Delta}%",
            "brightness" => Delta is >= 0 ? $"Brightness +{Delta}%" : $"Brightness {Delta}%",
            "launch" => $"Launch {Target ?? ""}".Trim(),
            "keys" => Chord ?? "Keys",
            "media" => Command?.ToLowerInvariant() switch
            {
                "play_pause" or "playpause" => "Play/Pause",
                "next" => "Next Track",
                "previous" or "prev" => "Previous Track",
                _ => Command ?? "Media"
            },
            _ => "None"
        };
    }

    public ActionConfig Clone() => new()
    {
        Type = Type,
        Delta = Delta,
        Target = Target,
        Arguments = Arguments,
        Chord = Chord,
        Command = Command,
        ExitActiveBefore = ExitActiveBefore,
        MaximizeIfRunning = MaximizeIfRunning
    };
}

public sealed class ActivationConfig
{
    [JsonPropertyName("fourFingerTap")]
    public bool FourFingerTap { get; set; } = true;

    [JsonPropertyName("idleTimeoutSec")]
    public int IdleTimeoutSec { get; set; } = 10;

    [JsonPropertyName("edgesAlwaysOn")]
    public bool EdgesAlwaysOn { get; set; } = false;

    [JsonPropertyName("toggleHotkey")]
    public string ToggleHotkey { get; set; } = "Ctrl+Alt+T";
}

public sealed class ZoneConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    [JsonPropertyName("label")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Label { get; set; }

    [JsonPropertyName("rect")]
    public NormalizedRect Rect { get; set; }

    [JsonPropertyName("priority")]
    public int Priority { get; set; } = 1;

    [JsonPropertyName("trigger")]
    public ZoneTrigger Trigger { get; set; } = ZoneTrigger.Tap;

    [JsonPropertyName("axis")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SlideAxis? Axis { get; set; }

    [JsonPropertyName("stepMm")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? StepMm { get; set; }

    [JsonPropertyName("up")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionConfig? Up { get; set; }

    [JsonPropertyName("down")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionConfig? Down { get; set; }

    [JsonPropertyName("action")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ActionConfig? Action { get; set; }

    [JsonIgnore]
    public string DisplayLabel => !string.IsNullOrWhiteSpace(Label)
        ? Label
        : Trigger == ZoneTrigger.Tap
            ? Action?.Describe() ?? Id
            : $"{Axis} ({Id})";

    public ZoneConfig Clone() => new()
    {
        Id = Id,
        Label = Label,
        Rect = Rect,
        Priority = Priority,
        Trigger = Trigger,
        Axis = Axis,
        StepMm = StepMm,
        Up = Up?.Clone(),
        Down = Down?.Clone(),
        Action = Action?.Clone()
    };
}

public sealed class OverlayConfig
{
    [JsonPropertyName("position")]
    public string Position { get; set; } = "bottom_center";

    [JsonPropertyName("widthPx")]
    public double WidthPx { get; set; } = 300;

    [JsonPropertyName("opacity")]
    public double Opacity { get; set; } = 0.92;

    [JsonPropertyName("showOnFourFingerTap")]
    public bool ShowOnFourFingerTap { get; set; } = true;

    [JsonPropertyName("liquidGlassUi")]
    public bool LiquidGlassUi { get; set; } = true;
}

public sealed class ShapeSamplePoint
{
    [JsonPropertyName("x")]
    public double X { get; set; }

    [JsonPropertyName("y")]
    public double Y { get; set; }
}

public sealed class ShapeConfig
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("action")]
    public ActionConfig Action { get; set; } = new();

    [JsonPropertyName("samples")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<List<ShapeSamplePoint>>? Samples { get; set; }
}

public sealed class ShapeRecognitionConfig
{
    [JsonPropertyName("scoreThreshold")]
    public double ScoreThreshold { get; set; } = 0.80;

    [JsonPropertyName("minStrokeLengthMm")]
    public double MinStrokeLengthMm { get; set; } = 20.0;
}

public sealed class TrackDeckConfig
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    [JsonPropertyName("firstRunCompleted")]
    public bool FirstRunCompleted { get; set; } = false;

    [JsonPropertyName("activation")]
    public ActivationConfig Activation { get; set; } = new();

    [JsonPropertyName("zones")]
    public List<ZoneConfig> Zones { get; set; } = [];

    [JsonPropertyName("shapes")]
    public List<ShapeConfig> Shapes { get; set; } = [];

    [JsonPropertyName("shapeRecognition")]
    public ShapeRecognitionConfig ShapeRecognition { get; set; } = new();

    [JsonPropertyName("overlay")]
    public OverlayConfig Overlay { get; set; } = new();

    public static TrackDeckConfig CreateDefault() => new()
    {
        Version = CurrentVersion,
        FirstRunCompleted = false,
        Activation = new ActivationConfig
        {
            FourFingerTap = true,
            IdleTimeoutSec = 10,
            EdgesAlwaysOn = true,
            ToggleHotkey = "Ctrl+Alt+T"
        },
        Zones =
        [
            new ZoneConfig
            {
                Id = "brightness",
                Label = "Brightness",
                Rect = new NormalizedRect(0.0, 0.0, 0.12, 1.0),
                Priority = 1,
                Trigger = ZoneTrigger.Slide,
                Axis = SlideAxis.Vertical,
                StepMm = 4,
                Up = new ActionConfig { Type = "brightness", Delta = 5 },
                Down = new ActionConfig { Type = "brightness", Delta = -5 }
            },
            new ZoneConfig
            {
                Id = "vol",
                Label = "Volume",
                Rect = new NormalizedRect(0.88, 0.0, 0.12, 1.0),
                Priority = 1,
                Trigger = ZoneTrigger.Slide,
                Axis = SlideAxis.Vertical,
                StepMm = 4,
                Up = new ActionConfig { Type = "volume", Delta = 3 },
                Down = new ActionConfig { Type = "volume", Delta = -3 }
            },
            new ZoneConfig
            {
                Id = "shot",
                Label = "Screenshot",
                Rect = new NormalizedRect(0.12, 0.0, 0.38, 0.12),
                Priority = 2,
                Trigger = ZoneTrigger.Tap,
                Action = new ActionConfig { Type = "keys", Chord = "Win+Shift+S", ExitActiveBefore = true }
            },
            new ZoneConfig
            {
                Id = "media",
                Label = "Play/Pause",
                Rect = new NormalizedRect(0.50, 0.0, 0.38, 0.12),
                Priority = 2,
                Trigger = ZoneTrigger.Tap,
                Action = new ActionConfig { Type = "media", Command = "play_pause" }
            },
            new ZoneConfig
            {
                Id = "Min",
                Label = "Minimise",
                Rect = new NormalizedRect(0.12, 0.87, 0.25, 0.13),
                Priority = 3,
                Trigger = ZoneTrigger.Tap,
                Action = new ActionConfig { Type = "keys", Chord = "Win+Down" }
            },
            new ZoneConfig
            {
                Id = "Max",
                Label = "Maximise",
                Rect = new NormalizedRect(0.37, 0.87, 0.25, 0.13),
                Priority = 3,
                Trigger = ZoneTrigger.Tap,
                Action = new ActionConfig { Type = "keys", Chord = "Win+Up", ExitActiveBefore = true }
            },
            new ZoneConfig
            {
                Id = "Exit_2",
                Label = "Exit",
                Rect = new NormalizedRect(0.62, 0.87, 0.26, 0.13),
                Priority = 3,
                Trigger = ZoneTrigger.Tap,
                Action = new ActionConfig { Type = "keys", Chord = "Alt+F4", ExitActiveBefore = true }
            }
        ],
        Shapes = [],
        Overlay = new OverlayConfig()
    };
}
