using TrackDeck.Core;
using Xunit;

namespace TrackDeck.Tests;

public sealed class GestureEngineTests
{
    private const double PadW = 122.0;
    private const double PadH = 77.0;

    private static TouchContact Finger(uint id, bool down, double x, double y, bool confidence = true) =>
        new(id, down, confidence, x, y, x * PadW, y * PadH);

    private static TouchFrame Frame(long tsMs, params TouchContact[] contacts) =>
        new(tsMs, PadW, PadH, contacts);

    [Fact]
    public void RecordedFourFingerTap_TogglesActiveAndNormal()
    {
        // Replayed from real ELAN hardware capture in Result.txt (F#328..F#350):
        // ScanTime 45182 -> 46752 = 157 ms (< 250 ms), max displacement < 0.2 mm (< 3 mm).
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        Assert.Equal(OperatingMode.Normal, engine.Mode);

        var frames = new[]
        {
            Frame(0,   Finger(0, true, 0.396, 0.203), Finger(1, true, 0.551, 0.170)),
            Frame(24,  Finger(0, true, 0.396, 0.203), Finger(1, true, 0.551, 0.170), Finger(2, true, 0.241, 0.478), Finger(3, true, 0.771, 0.343)),
            Frame(108, Finger(0, true, 0.396, 0.203), Finger(1, true, 0.551, 0.170), Finger(2, true, 0.241, 0.478), Finger(3, true, 0.770, 0.342)),
            Frame(150, Finger(0, true, 0.396, 0.203), Finger(1, true, 0.551, 0.170), Finger(2, false, 0.241, 0.478), Finger(3, false, 0.769, 0.342)),
            Frame(157, Finger(0, false, 0.396, 0.203), Finger(1, false, 0.551, 0.170))
        };

        var events = frames.SelectMany(f => engine.ProcessFrame(f).Events).ToList();
        Assert.Single(events.OfType<ModeChangedEvent>());
        var modeEvt = events.OfType<ModeChangedEvent>().First();
        Assert.Equal(OperatingMode.Normal, modeEvt.PreviousMode);
        Assert.Equal(OperatingMode.Active, modeEvt.NewMode);
        Assert.Equal(ModeChangeReason.FourFingerTap, modeEvt.Reason);
        Assert.Equal(OperatingMode.Active, engine.Mode);

        // Second four-finger tap exits back to Normal.
        long baseTs = 1000;
        var exitEvents = frames
            .Select(f => f with { TimestampMs = f.TimestampMs + baseTs })
            .SelectMany(f => engine.ProcessFrame(f).Events)
            .ToList();

        Assert.Single(exitEvents.OfType<ModeChangedEvent>());
        Assert.Equal(OperatingMode.Normal, engine.Mode);
    }

    [Fact]
    public void RecordedFourFingerSlide_DoesNotToggleMode()
    {
        // Replayed from real ELAN hardware capture in Result.txt (F#903..F#930):
        // Duration 194 ms, fingers slide ~13 mm downward -> must NOT toggle.
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());

        var frames = new[]
        {
            Frame(0,   Finger(0, true, 0.261, 0.482), Finger(1, true, 0.429, 0.234)),
            Frame(40,  Finger(0, true, 0.261, 0.482), Finger(1, true, 0.429, 0.234), Finger(2, true, 0.582, 0.232), Finger(3, true, 0.775, 0.423)),
            Frame(110, Finger(0, true, 0.261, 0.502), Finger(1, true, 0.427, 0.250), Finger(2, true, 0.580, 0.244), Finger(3, true, 0.773, 0.436)),
            Frame(180, Finger(0, true, 0.259, 0.650), Finger(1, true, 0.407, 0.403), Finger(2, true, 0.553, 0.379), Finger(3, true, 0.743, 0.547)),
            Frame(187, Finger(0, false, 0.259, 0.650), Finger(1, true, 0.406, 0.410), Finger(2, true, 0.552, 0.385), Finger(3, false, 0.743, 0.547)),
            Frame(194, Finger(1, false, 0.406, 0.410), Finger(2, false, 0.552, 0.385))
        };

        var events = frames.SelectMany(f => engine.ProcessFrame(f).Events).ToList();
        Assert.Empty(events.OfType<ModeChangedEvent>());
        Assert.Equal(OperatingMode.Normal, engine.Mode);
    }

    [Fact]
    public void FourFingerTap_Over250Ms_DoesNotToggleMode()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.ProcessFrame(Frame(0,
            Finger(0, true, 0.2, 0.3), Finger(1, true, 0.4, 0.3),
            Finger(2, true, 0.6, 0.3), Finger(3, true, 0.8, 0.3)));
        var outUp = engine.ProcessFrame(Frame(260,
            Finger(0, false, 0.2, 0.3), Finger(1, false, 0.4, 0.3),
            Finger(2, false, 0.6, 0.3), Finger(3, false, 0.8, 0.3)));

        Assert.Equal(OperatingMode.Normal, outUp.Mode);
        Assert.Empty(outUp.Events);
    }

    [Fact]
    public void RecordedRightEdgeVerticalSlides_EmitExactVolumeSteps()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        // Replayed from Result.txt F#351..F#510: x ~ 0.992, y from 0.751 (57.8mm) up to 0.123 (9.4mm).
        // Travel = 48.4 mm / 4 mm step = 12 Up steps.
        var upYs = new[] { 0.751, 0.720, 0.647, 0.571, 0.490, 0.405, 0.309, 0.231, 0.172, 0.129, 0.123 };
        var upEvents = new List<ZoneSlideStepEvent>();
        long ts = 100;
        foreach (double y in upYs)
        {
            var res = engine.ProcessFrame(Frame(ts += 50, Finger(0, true, 0.992, y)));
            Assert.True(res.ShouldSuppressPointer);
            Assert.Equal("vol", res.ActiveZoneId);
            upEvents.AddRange(res.Events.OfType<ZoneSlideStepEvent>());
        }
        var liftUp = engine.ProcessFrame(Frame(ts + 50, Finger(0, false, 0.993, 0.123)));
        upEvents.AddRange(liftUp.Events.OfType<ZoneSlideStepEvent>());
        Assert.False(liftUp.ShouldSuppressPointer);

        Assert.Equal(12, upEvents.Count);
        Assert.All(upEvents, e =>
        {
            Assert.Equal("vol", e.Zone.Id);
            Assert.Equal(SlideDirection.Up, e.Direction);
            Assert.Equal("volume", e.Action.Type);
            Assert.Equal(3, e.Action.Delta);
        });

        // Replayed from Result.txt F#511..F#640: y from 0.107 (8.2mm) down to 0.741 (57.0mm).
        // Travel = 48.8 mm / 4 mm step = 12 Down steps.
        var downYs = new[] { 0.107, 0.137, 0.250, 0.330, 0.418, 0.570, 0.703, 0.748, 0.741 };
        var downEvents = new List<ZoneSlideStepEvent>();
        foreach (double y in downYs)
        {
            var res = engine.ProcessFrame(Frame(ts += 50, Finger(0, true, 0.992, y)));
            downEvents.AddRange(res.Events.OfType<ZoneSlideStepEvent>());
        }
        engine.ProcessFrame(Frame(ts + 50, Finger(0, false, 0.997, 0.741)));

        Assert.Equal(12, downEvents.Count);
        Assert.All(downEvents, e =>
        {
            Assert.Equal(SlideDirection.Down, e.Direction);
            Assert.Equal(-3, e.Action.Delta);
        });
    }

    [Fact]
    public void RecordedLeftEdgeSlide_EmitsBrightnessDownSteps()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        // Replayed from Result.txt F#656..F#734: x ~ 0.001, y from 0.180 (13.9mm) down to 0.659 (50.8mm).
        // Travel = 36.9 mm / 4 mm = 9 Down steps.
        var ys = new[] { 0.180, 0.218, 0.304, 0.396, 0.483, 0.555, 0.620, 0.668, 0.659 };
        var steps = new List<ZoneSlideStepEvent>();
        long ts = 100;
        foreach (double y in ys)
            steps.AddRange(engine.ProcessFrame(Frame(ts += 40, Finger(0, true, 0.001, y))).Events.OfType<ZoneSlideStepEvent>());
        engine.ProcessFrame(Frame(ts + 40, Finger(0, false, 0.000, 0.659)));

        Assert.Equal(9, steps.Count);
        Assert.All(steps, s =>
        {
            Assert.Equal("brightness", s.Zone.Id);
            Assert.Equal(-5, s.Action.Delta);
        });
    }

    [Fact]
    public void SlideGesture_StaysLockedToStartZone_EvenAfterLeavingRect()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        // Start inside right volume zone (x=0.95), then drift into middle (x=0.50) while sliding up 12 mm.
        var events = new List<ZoneSlideStepEvent>();
        events.AddRange(engine.ProcessFrame(Frame(10, Finger(0, true, 0.95, 0.70))).Events.OfType<ZoneSlideStepEvent>());
        events.AddRange(engine.ProcessFrame(Frame(40, Finger(0, true, 0.50, 0.70 - 12.5 / PadH))).Events.OfType<ZoneSlideStepEvent>());
        engine.ProcessFrame(Frame(80, Finger(0, false, 0.50, 0.70 - 12.5 / PadH)));

        Assert.Equal(3, events.Count);
        Assert.All(events, e => Assert.Equal("vol", e.Zone.Id));
    }

    [Fact]
    public void TopTapZone_FiresOnShortTap_IgnoresLongOrDrag()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        // Short tap inside "shot" zone [0.12, 0.0, 0.38, 0.12]
        engine.ProcessFrame(Frame(100, Finger(0, true, 0.30, 0.05)));
        var tapOut = engine.ProcessFrame(Frame(190, Finger(0, false, 0.30, 0.05)));
        var tapped = Assert.Single(tapOut.Events.OfType<ZoneTappedEvent>());
        Assert.Equal("shot", tapped.Zone.Id);
        Assert.Equal("Win+Shift+S", tapped.Action.Chord);

        // Too long (300 ms) -> ignored.
        engine.ProcessFrame(Frame(500, Finger(0, true, 0.30, 0.05)));
        var longOut = engine.ProcessFrame(Frame(800, Finger(0, false, 0.30, 0.05)));
        Assert.Empty(longOut.Events);

        // Moved >= 3 mm -> ignored.
        engine.ProcessFrame(Frame(1000, Finger(0, true, 0.30, 0.05)));
        engine.ProcessFrame(Frame(1050, Finger(0, true, 0.30 + 4.0 / PadW, 0.05)));
        var dragOut = engine.ProcessFrame(Frame(1100, Finger(0, false, 0.30 + 4.0 / PadW, 0.05)));
        Assert.Empty(dragOut.Events);
    }

    [Fact]
    public void RecordedMiddleSingleTap_ExitsActiveMode()
    {
        // Replayed from Result.txt F#1219..F#1232: (0.488, 0.549), duration 91 ms.
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        engine.ProcessFrame(Frame(100, Finger(0, true, 0.488, 0.549)));
        var outUp = engine.ProcessFrame(Frame(191, Finger(0, false, 0.488, 0.549)));

        Assert.Equal(OperatingMode.Normal, outUp.Mode);
        var evt = Assert.Single(outUp.Events.OfType<ModeChangedEvent>());
        Assert.Equal(ModeChangeReason.MiddleTap, evt.Reason);
    }

    [Fact]
    public void OverlappingCornerSlideZones_PickMatchingAxisAfter3Mm()
    {
        var cfg = new TrackDeckConfig
        {
            Activation = new ActivationConfig { FourFingerTap = true, IdleTimeoutSec = 10 },
            Zones =
            [
                new ZoneConfig
                {
                    Id = "vert",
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
                    Id = "horiz",
                    Rect = new NormalizedRect(0.0, 0.85, 1.0, 0.15),
                    Priority = 2,
                    Trigger = ZoneTrigger.Slide,
                    Axis = SlideAxis.Horizontal,
                    StepMm = 4,
                    Up = new ActionConfig { Type = "media", Command = "next" },
                    Down = new ActionConfig { Type = "media", Command = "previous" }
                }
            ]
        };

        var engine = new GestureEngine(cfg);
        engine.SetMode(OperatingMode.Active, 0);

        // Start in bottom-right corner (0.94, 0.92). Move vertically UP 8 mm -> must pick "vert" despite lower priority!
        engine.ProcessFrame(Frame(0, Finger(0, true, 0.94, 0.92)));
        var vertOut = engine.ProcessFrame(Frame(50, Finger(0, true, 0.94, 0.92 - 8.5 / PadH)));
        engine.ProcessFrame(Frame(80, Finger(0, false, 0.94, 0.92 - 8.5 / PadH)));
        var vertSteps = vertOut.Events.OfType<ZoneSlideStepEvent>().ToList();
        Assert.Equal(2, vertSteps.Count);
        Assert.All(vertSteps, s => Assert.Equal("vert", s.Zone.Id));

        // Start in bottom-right corner again. Move horizontally LEFT 8 mm -> must pick "horiz".
        engine.ProcessFrame(Frame(200, Finger(0, true, 0.94, 0.92)));
        var horizOut = engine.ProcessFrame(Frame(250, Finger(0, true, 0.94 - 8.5 / PadW, 0.92)));
        engine.ProcessFrame(Frame(280, Finger(0, false, 0.94 - 8.5 / PadW, 0.92)));
        var horizSteps = horizOut.Events.OfType<ZoneSlideStepEvent>().ToList();
        Assert.Equal(2, horizSteps.Count);
        Assert.All(horizSteps, s =>
        {
            Assert.Equal("horiz", s.Zone.Id);
            Assert.Equal(SlideDirection.Left, s.Direction);
        });
    }

    [Fact]
    public void EdgesAlwaysOn_OnlyTriggersWhenMovingAlongAxis()
    {
        var cfg = TrackDeckConfig.CreateDefault();
        cfg.Activation.EdgesAlwaysOn = true;
        var engine = new GestureEngine(cfg);
        Assert.Equal(OperatingMode.Normal, engine.Mode);

        // Land on right edge and drag INWARD horizontally 10 mm -> must disqualify, zero steps.
        engine.ProcessFrame(Frame(0, Finger(0, true, 0.95, 0.50)));
        var inward = engine.ProcessFrame(Frame(50, Finger(0, true, 0.95 - 10.0 / PadW, 0.50)));
        var inwardThenUp = engine.ProcessFrame(Frame(100, Finger(0, true, 0.95 - 10.0 / PadW, 0.50 - 15.0 / PadH)));
        engine.ProcessFrame(Frame(120, Finger(0, false, 0.95 - 10.0 / PadW, 0.50 - 15.0 / PadH)));
        Assert.Empty(inward.Events);
        Assert.Empty(inwardThenUp.Events);
        Assert.False(inward.ShouldSuppressPointer);

        // Land on right edge and move vertically UP 8.5 mm -> triggers volume Up steps.
        engine.ProcessFrame(Frame(300, Finger(0, true, 0.95, 0.50)));
        var up = engine.ProcessFrame(Frame(350, Finger(0, true, 0.95, 0.50 - 8.5 / PadH)));
        Assert.True(up.ShouldSuppressPointer);
        var steps = up.Events.OfType<ZoneSlideStepEvent>().ToList();
        Assert.Equal(2, steps.Count);
        Assert.All(steps, s => Assert.Equal("vol", s.Zone.Id));
    }

    [Fact]
    public void PalmContacts_AreIgnored()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        // Palm inside shot zone and palm moving in vol zone.
        var out1 = engine.ProcessFrame(Frame(10, Finger(0, true, 0.30, 0.05, confidence: false)));
        var out2 = engine.ProcessFrame(Frame(50, Finger(0, false, 0.30, 0.05, confidence: false)));
        Assert.Empty(out1.ConfidentContacts);
        Assert.False(out1.AnyConfidentContactDown);
        Assert.False(out1.ShouldSuppressPointer);
        Assert.Empty(out2.Events);
    }

    [Fact]
    public void IdleTimeout_ExitsActiveMode()
    {
        var cfg = TrackDeckConfig.CreateDefault();
        cfg.Activation.IdleTimeoutSec = 10;
        var engine = new GestureEngine(cfg);

        engine.SetMode(OperatingMode.Active, 1000);
        Assert.Equal(OperatingMode.Active, engine.Tick(10_999).Mode);

        var timedOut = engine.Tick(11_000);
        Assert.Equal(OperatingMode.Normal, timedOut.Mode);
        var evt = Assert.Single(timedOut.Events.OfType<ModeChangedEvent>());
        Assert.Equal(ModeChangeReason.IdleTimeout, evt.Reason);
    }

    [Fact]
    public void StrokeInDrawArea_EmitsStrokeCompletedEvent()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        engine.ProcessFrame(Frame(0, Finger(0, true, 0.30, 0.50)));
        engine.ProcessFrame(Frame(30, Finger(0, true, 0.45, 0.50)));
        engine.ProcessFrame(Frame(60, Finger(0, true, 0.60, 0.50)));
        var end = engine.ProcessFrame(Frame(90, Finger(0, false, 0.60, 0.50)));

        var stroke = Assert.Single(end.Events.OfType<StrokeCompletedEvent>());
        Assert.Equal(OperatingMode.Active, engine.Mode);
        Assert.True(stroke.PathLengthMm > 30.0);
        Assert.True(stroke.Points.Count >= 3);
    }

    [Fact]
    public void SecondFingerLanding_CancelsPendingSingleFingerTap()
    {
        var engine = new GestureEngine(TrackDeckConfig.CreateDefault());
        engine.SetMode(OperatingMode.Active, 0);

        engine.ProcessFrame(Frame(0, Finger(0, true, 0.30, 0.05)));
        engine.ProcessFrame(Frame(20, Finger(0, true, 0.30, 0.05), Finger(1, true, 0.60, 0.50)));
        var end = engine.ProcessFrame(Frame(60, Finger(0, false, 0.30, 0.05), Finger(1, false, 0.60, 0.50)));

        Assert.Empty(end.Events.OfType<ZoneTappedEvent>());
    }
}
