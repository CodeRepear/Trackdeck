using System.Text.Json;
using System.Text.Json.Serialization;

namespace TrackDeck.Core;

public enum OperatingMode
{
    Normal,
    Active
}

public enum ModeChangeReason
{
    FourFingerTap,
    Hotkey,
    MiddleTap,
    Escape,
    IdleTimeout,
    EmergencyDisable,
    Manual
}

[JsonConverter(typeof(JsonStringEnumConverter<ZoneTrigger>))]
public enum ZoneTrigger
{
    Slide,
    Tap
}

[JsonConverter(typeof(JsonStringEnumConverter<SlideAxis>))]
public enum SlideAxis
{
    Vertical,
    Horizontal
}

public enum SlideDirection
{
    Up,
    Down,
    Left,
    Right
}

public readonly record struct TouchPoint(double X, double Y, double XMm, double YMm);

public readonly record struct TouchContact(
    uint Id,
    bool TipSwitch,
    bool Confidence,
    double X,
    double Y,
    double XMm,
    double YMm);

public sealed record TouchFrame(
    long TimestampMs,
    double PadWidthMm,
    double PadHeightMm,
    IReadOnlyList<TouchContact> Contacts);

/// <summary>
/// Normalized rectangle in pad coordinates [x, y, width, height] in 0..1.
/// Origin (0,0) is top-left of the touchpad; (1,1) is bottom-right.
/// </summary>
[JsonConverter(typeof(NormalizedRectJsonConverter))]
public readonly record struct NormalizedRect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Contains(double x, double y)
    {
        return x >= X && x <= X + Width && y >= Y && y <= Y + Height;
    }

    public NormalizedRect Clamped()
    {
        double x = Math.Clamp(X, 0.0, 1.0);
        double y = Math.Clamp(Y, 0.0, 1.0);
        double w = Math.Clamp(Width, 0.0, 1.0 - x);
        double h = Math.Clamp(Height, 0.0, 1.0 - y);
        return new NormalizedRect(x, y, w, h);
    }
}

public sealed class NormalizedRectJsonConverter : JsonConverter<NormalizedRect>
{
    public override NormalizedRect Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("Expected rect array [x, y, width, height].");

        Span<double> values = stackalloc double[4];
        int count = 0;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (count >= 4)
                throw new JsonException("Rect array must contain exactly 4 numbers.");
            values[count++] = reader.GetDouble();
        }

        if (count != 4)
            throw new JsonException("Rect array must contain exactly 4 numbers.");

        return new NormalizedRect(values[0], values[1], values[2], values[3]);
    }

    public override void Write(Utf8JsonWriter writer, NormalizedRect value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        writer.WriteNumberValue(Math.Round(value.X, 4));
        writer.WriteNumberValue(Math.Round(value.Y, 4));
        writer.WriteNumberValue(Math.Round(value.Width, 4));
        writer.WriteNumberValue(Math.Round(value.Height, 4));
        writer.WriteEndArray();
    }
}
