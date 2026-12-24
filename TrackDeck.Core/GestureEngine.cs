namespace TrackDeck.Core;

public abstract record GestureEvent;

public sealed record ModeChangedEvent(
    OperatingMode PreviousMode,
    OperatingMode NewMode,
    ModeChangeReason Reason) : GestureEvent;

public sealed record ZoneSlideStepEvent(
    ZoneConfig Zone,
    SlideDirection Direction,
    ActionConfig Action,
    int StepNumber) : GestureEvent;

public sealed record ZoneTappedEvent(
    ZoneConfig Zone,
    ActionConfig Action) : GestureEvent;

public sealed record StrokeCompletedEvent(
    IReadOnlyList<TouchPoint> Points,
    double PathLengthMm) : GestureEvent;

public sealed record EngineOutput(
    OperatingMode Mode,
    bool AnyConfidentContactDown,
    bool ShouldSuppressPointer,
    string? ActiveZoneId,
    IReadOnlyList<TouchPoint> LiveStroke,
    IReadOnlyList<TouchContact> ConfidentContacts,
    IReadOnlyList<GestureEvent> Events);

/// <summary>
/// UI-free gesture state machine implementing TrackDeck modes, four-finger tap toggle,
/// single-finger middle tap exit, idle timeout, zone lock/priority/corner axis disambiguation,
/// edgesAlwaysOn, slide step emission, tap detection, and stroke capture.
/// </summary>
public sealed class GestureEngine
{
    public const double TapMaxDurationMs = 250.0;
    public const double TapMaxMovementMm = 3.0;
    public const double AxisDecisionMm = 3.0;

    private readonly List<GestureEvent> _pendingEvents = [];
    private readonly Dictionary<uint, ActiveContactState> _contacts = [];
    private readonly List<TouchPoint> _currentStroke = [];

    private IReadOnlyList<ZoneConfig> _zones;
    private ActivationConfig _activation;

    private OperatingMode _mode = OperatingMode.Normal;
    private long _lastActivityMs;
    private bool _hasActivityTimestamp;

    // Multi-finger sequence tracking (from 0 -> >=1 contacts until all lift back to 0).
    private bool _sequenceActive;
    private long _sequenceStartMs;
    private readonly HashSet<uint> _sequenceContactIds = [];
    private double _sequenceMaxDisplacementMm;
    private bool _sequenceDisqualifiedSingleFinger;

    // Single-finger gesture ownership.
    private enum SingleGestureKind
    {
        None,
        PendingCornerAxis,
        LockedZone,
        DrawArea,
        Cancelled
    }

    private SingleGestureKind _singleKind = SingleGestureKind.None;
    private uint _singleContactId;
    private long _singleStartMs;
    private TouchPoint _singleStartPoint;
    private double _singleMaxDispMm;
    private IReadOnlyList<ZoneConfig> _candidateZones = [];
    private ZoneConfig? _lockedZone;
    private bool _normalEdgeAxisQualified;
    private bool _normalEdgeDisqualified;
    private double _slideAnchorMm;
    private int _slideStepCount;
    private double _strokePathLengthMm;
    private TouchPoint _lastStrokePoint;
    private bool _startedInNormalMode;

    private sealed class ActiveContactState
    {
        public required uint Id { get; init; }
        public required TouchPoint Start { get; init; }
        public required TouchPoint Current { get; set; }
        public double MaxDisplacementMm { get; set; }
    }

    public OperatingMode Mode => _mode;

    public GestureEngine(TrackDeckConfig config)
    {
        _zones = config.Zones.Select(z => z.Clone()).ToList();
        _activation = CloneActivation(config.Activation);
    }

    public GestureEngine(IReadOnlyList<ZoneConfig> zones, ActivationConfig activation)
    {
        _zones = zones.Select(z => z.Clone()).ToList();
        _activation = CloneActivation(activation);
    }

    public void UpdateConfig(TrackDeckConfig config)
    {
        _zones = config.Zones.Select(z => z.Clone()).ToList();
        _activation = CloneActivation(config.Activation);
        ResetGestureState();
    }

    public EngineOutput ToggleMode(long nowMs, ModeChangeReason reason = ModeChangeReason.Hotkey)
    {
        var target = _mode == OperatingMode.Normal ? OperatingMode.Active : OperatingMode.Normal;
        return SetMode(target, nowMs, reason);
    }

    public EngineOutput SetMode(OperatingMode target, long nowMs, ModeChangeReason reason = ModeChangeReason.Manual)
    {
        _pendingEvents.Clear();
        if (_mode != target)
        {
            TransitionMode(target, nowMs, reason);
            ResetGestureState();
        }
        return BuildOutput();
    }

    public EngineOutput Tick(long nowMs)
    {
        _pendingEvents.Clear();
        CheckIdleTimeout(nowMs);
        return BuildOutput();
    }

    public EngineOutput ProcessFrame(TouchFrame frame)
    {
        _pendingEvents.Clear();

        // Filter out palm contacts (Confidence = false) per spec section 3.
        var confidentContacts = new List<TouchContact>(frame.Contacts.Count);
        var presentIds = new HashSet<uint>();
        var downThisFrame = new List<TouchContact>(frame.Contacts.Count);
        var liftedThisFrame = new List<TouchContact>();

        foreach (var c in frame.Contacts)
        {
            if (!c.Confidence)
                continue;

            confidentContacts.Add(c);
            presentIds.Add(c.Id);

            if (c.TipSwitch)
                downThisFrame.Add(c);
            else
                liftedThisFrame.Add(c);
        }

        // Also treat any previously-down contact absent from this complete frame as lifted.
        foreach (var existingId in _contacts.Keys)
        {
            if (!presentIds.Contains(existingId))
            {
                var st = _contacts[existingId];
                liftedThisFrame.Add(new TouchContact(existingId, false, true, st.Current.X, st.Current.Y, st.Current.XMm, st.Current.YMm));
            }
        }

        if (downThisFrame.Count > 0 || liftedThisFrame.Count > 0)
        {
            _lastActivityMs = frame.TimestampMs;
            _hasActivityTimestamp = true;
        }
        else
        {
            CheckIdleTimeout(frame.TimestampMs);
        }

        // Start a new multi-finger sequence if none is active and fingers landed.
        if (!_sequenceActive && downThisFrame.Count > 0)
        {
            _sequenceActive = true;
            _sequenceStartMs = frame.TimestampMs;
            _sequenceContactIds.Clear();
            _sequenceMaxDisplacementMm = 0.0;
            _sequenceDisqualifiedSingleFinger = false;
        }

        // Track newly landed and updated down contacts.
        foreach (var c in downThisFrame)
        {
            var pt = new TouchPoint(c.X, c.Y, c.XMm, c.YMm);
            if (!_contacts.TryGetValue(c.Id, out var state))
            {
                state = new ActiveContactState
                {
                    Id = c.Id,
                    Start = pt,
                    Current = pt,
                    MaxDisplacementMm = 0.0
                };
                _contacts[c.Id] = state;
                _sequenceContactIds.Add(c.Id);

                HandleContactDown(state, frame.TimestampMs);
            }
            else
            {
                state.Current = pt;
                double disp = DistanceMm(state.Start, pt);
                if (disp > state.MaxDisplacementMm)
                    state.MaxDisplacementMm = disp;
                if (disp > _sequenceMaxDisplacementMm)
                    _sequenceMaxDisplacementMm = disp;

                HandleContactMove(state, frame.TimestampMs);
            }
        }

        // Handle lifted contacts.
        foreach (var c in liftedThisFrame)
        {
            if (_contacts.Remove(c.Id, out var state))
            {
                var pt = new TouchPoint(c.X, c.Y, c.XMm, c.YMm);
                state.Current = pt;
                double disp = DistanceMm(state.Start, pt);
                if (disp > state.MaxDisplacementMm)
                    state.MaxDisplacementMm = disp;
                if (disp > _sequenceMaxDisplacementMm)
                    _sequenceMaxDisplacementMm = disp;

                HandleContactUp(state, frame.TimestampMs);
            }
        }

        // End of sequence when all fingers are lifted.
        if (_sequenceActive && _contacts.Count == 0)
        {
            long durationMs = frame.TimestampMs - _sequenceStartMs;
            bool isFourFingerTap =
                _activation.FourFingerTap &&
                _sequenceContactIds.Count == 4 &&
                durationMs < TapMaxDurationMs &&
                _sequenceMaxDisplacementMm < TapMaxMovementMm;

            if (isFourFingerTap)
            {
                var nextMode = _mode == OperatingMode.Normal ? OperatingMode.Active : OperatingMode.Normal;
                TransitionMode(nextMode, frame.TimestampMs, ModeChangeReason.FourFingerTap);
            }

            _sequenceActive = false;
            _sequenceContactIds.Clear();
            _sequenceMaxDisplacementMm = 0.0;
            _sequenceDisqualifiedSingleFinger = false;
            ClearSingleGesture();
        }

        bool anyDown = _contacts.Count > 0;
        bool shouldSuppress =
            (_mode == OperatingMode.Active && anyDown) ||
            (_mode == OperatingMode.Normal && _startedInNormalMode && _normalEdgeAxisQualified && anyDown);

        return new EngineOutput(
            _mode,
            anyDown,
            shouldSuppress,
            GetActiveZoneId(),
            _currentStroke.Count > 0 ? _currentStroke.ToArray() : [],
            confidentContacts,
            _pendingEvents.Count > 0 ? _pendingEvents.ToArray() : []);
    }

    private void HandleContactDown(ActiveContactState state, long timestampMs)
    {
        // A second finger joining cancels any single-finger zone/stroke gesture immediately.
        if (_sequenceContactIds.Count > 1)
        {
            if (!_sequenceDisqualifiedSingleFinger)
            {
                _sequenceDisqualifiedSingleFinger = true;
                ClearSingleGesture();
            }
            return;
        }

        _singleContactId = state.Id;
        _singleStartMs = timestampMs;
        _singleStartPoint = state.Start;
        _singleMaxDispMm = 0.0;
        _startedInNormalMode = _mode == OperatingMode.Normal;

        var candidates = ZoneHitTester.HitTest(_zones, state.Start.X, state.Start.Y);
        _candidateZones = candidates;

        if (_mode == OperatingMode.Normal)
        {
            if (!_activation.EdgesAlwaysOn || candidates.Count == 0)
            {
                _singleKind = SingleGestureKind.Cancelled;
                return;
            }

            // In Normal mode with edgesAlwaysOn, only slide zones are eligible.
            var slideCandidates = candidates.Where(z => z.Trigger == ZoneTrigger.Slide).ToList();
            if (slideCandidates.Count == 0)
            {
                _singleKind = SingleGestureKind.Cancelled;
                return;
            }

            _candidateZones = slideCandidates;
            _normalEdgeAxisQualified = false;
            _normalEdgeDisqualified = false;

            if (ZoneHitTester.RequiresAxisDisambiguation(slideCandidates))
            {
                _singleKind = SingleGestureKind.PendingCornerAxis;
            }
            else
            {
                LockSlideZone(slideCandidates[0], state.Start);
            }
            return;
        }

        // Active mode:
        if (candidates.Count == 0)
        {
            _singleKind = SingleGestureKind.DrawArea;
            _currentStroke.Clear();
            _currentStroke.Add(state.Start);
            _lastStrokePoint = state.Start;
            _strokePathLengthMm = 0.0;
            return;
        }

        if (ZoneHitTester.RequiresAxisDisambiguation(candidates))
        {
            _singleKind = SingleGestureKind.PendingCornerAxis;
            return;
        }

        var top = candidates[0];
        if (top.Trigger == ZoneTrigger.Slide)
        {
            LockSlideZone(top, state.Start);
        }
        else
        {
            _singleKind = SingleGestureKind.LockedZone;
            _lockedZone = top;
        }
    }

    private void HandleContactMove(ActiveContactState state, long timestampMs)
    {
        _ = timestampMs;
        if (_sequenceDisqualifiedSingleFinger || state.Id != _singleContactId)
            return;

        if (state.MaxDisplacementMm > _singleMaxDispMm)
            _singleMaxDispMm = state.MaxDisplacementMm;

        double dxMm = state.Current.XMm - _singleStartPoint.XMm;
        double dyMm = state.Current.YMm - _singleStartPoint.YMm;

        switch (_singleKind)
        {
            case SingleGestureKind.PendingCornerAxis:
                if (state.MaxDisplacementMm >= AxisDecisionMm)
                {
                    var selected = ZoneHitTester.SelectSlideByAxis(_candidateZones, dxMm, dyMm);
                    if (selected is not null)
                    {
                        LockSlideZone(selected, _singleStartPoint);
                        if (_startedInNormalMode)
                            _normalEdgeAxisQualified = true;
                        EmitSlideSteps(selected, state.Current);
                    }
                    else
                    {
                        _singleKind = SingleGestureKind.Cancelled;
                    }
                }
                break;

            case SingleGestureKind.LockedZone when _lockedZone is { Trigger: ZoneTrigger.Slide } zone:
                if (_startedInNormalMode && !_normalEdgeAxisQualified)
                {
                    if (_normalEdgeDisqualified)
                        return;

                    if (state.MaxDisplacementMm < AxisDecisionMm)
                        return;

                    bool onAxis = zone.Axis == SlideAxis.Vertical
                        ? Math.Abs(dyMm) >= Math.Abs(dxMm)
                        : Math.Abs(dxMm) >= Math.Abs(dyMm);

                    if (!onAxis)
                    {
                        _normalEdgeDisqualified = true;
                        _singleKind = SingleGestureKind.Cancelled;
                        _lockedZone = null;
                        return;
                    }

                    _normalEdgeAxisQualified = true;
                }

                EmitSlideSteps(zone, state.Current);
                break;

            case SingleGestureKind.DrawArea:
                double seg = DistanceMm(_lastStrokePoint, state.Current);
                if (seg >= 0.4)
                {
                    _currentStroke.Add(state.Current);
                    _strokePathLengthMm += seg;
                    _lastStrokePoint = state.Current;
                }
                break;
        }
    }

    private void HandleContactUp(ActiveContactState state, long timestampMs)
    {
        if (_sequenceDisqualifiedSingleFinger || state.Id != _singleContactId)
            return;

        if (state.MaxDisplacementMm > _singleMaxDispMm)
            _singleMaxDispMm = state.MaxDisplacementMm;

        long durationMs = timestampMs - _singleStartMs;
        bool isTap = durationMs < TapMaxDurationMs && _singleMaxDispMm < TapMaxMovementMm;

        switch (_singleKind)
        {
            case SingleGestureKind.PendingCornerAxis:
                if (!_startedInNormalMode && isTap)
                {
                    // If user tapped a corner that also has a tap zone, trigger it.
                    var tapZone = _candidateZones.FirstOrDefault(z => z.Trigger == ZoneTrigger.Tap);
                    if (tapZone?.Action is not null)
                        _pendingEvents.Add(new ZoneTappedEvent(tapZone, tapZone.Action));
                }
                break;

            case SingleGestureKind.LockedZone when _lockedZone is { Trigger: ZoneTrigger.Tap } tapZone:
                if (!_startedInNormalMode && isTap && tapZone.Action is not null)
                {
                    _pendingEvents.Add(new ZoneTappedEvent(tapZone, tapZone.Action));
                }
                break;

            case SingleGestureKind.LockedZone when _lockedZone is { Trigger: ZoneTrigger.Slide } slideZone:
                if (!_startedInNormalMode || _normalEdgeAxisQualified)
                    EmitSlideSteps(slideZone, state.Current);
                break;

            case SingleGestureKind.DrawArea:
                if (_mode == OperatingMode.Active)
                {
                    if (isTap)
                    {
                        TransitionMode(OperatingMode.Normal, timestampMs, ModeChangeReason.MiddleTap);
                    }
                    else
                    {
                        double tail = DistanceMm(_lastStrokePoint, state.Current);
                        if (tail > 0.05)
                        {
                            _currentStroke.Add(state.Current);
                            _strokePathLengthMm += tail;
                        }
                        _pendingEvents.Add(new StrokeCompletedEvent(_currentStroke.ToArray(), _strokePathLengthMm));
                    }
                }
                break;
        }

        ClearSingleGesture();
    }

    private void LockSlideZone(ZoneConfig zone, TouchPoint anchor)
    {
        _singleKind = SingleGestureKind.LockedZone;
        _lockedZone = zone;
        _slideAnchorMm = zone.Axis == SlideAxis.Vertical ? anchor.YMm : anchor.XMm;
        _slideStepCount = 0;
    }

    private void EmitSlideSteps(ZoneConfig zone, TouchPoint current)
    {
        double stepMm = zone.StepMm is > 0.1 ? zone.StepMm.Value : 4.0;
        double currentAxisMm = zone.Axis == SlideAxis.Vertical ? current.YMm : current.XMm;
        double delta = currentAxisMm - _slideAnchorMm;

        while (Math.Abs(delta) >= stepMm)
        {
            if (zone.Axis == SlideAxis.Vertical)
            {
                // Pad Y=0 is top edge: moving up physically decreases Y.
                bool isUp = delta < 0;
                _slideAnchorMm += isUp ? -stepMm : stepMm;
                delta = currentAxisMm - _slideAnchorMm;
                _slideStepCount++;

                var action = isUp ? zone.Up : zone.Down;
                if (action is not null)
                {
                    _pendingEvents.Add(new ZoneSlideStepEvent(
                        zone,
                        isUp ? SlideDirection.Up : SlideDirection.Down,
                        action,
                        _slideStepCount));
                }
            }
            else
            {
                bool isRight = delta > 0;
                _slideAnchorMm += isRight ? stepMm : -stepMm;
                delta = currentAxisMm - _slideAnchorMm;
                _slideStepCount++;

                var action = isRight ? zone.Up : zone.Down;
                if (action is not null)
                {
                    _pendingEvents.Add(new ZoneSlideStepEvent(
                        zone,
                        isRight ? SlideDirection.Right : SlideDirection.Left,
                        action,
                        _slideStepCount));
                }
            }
        }
    }

    private void CheckIdleTimeout(long nowMs)
    {
        if (_mode != OperatingMode.Active || _contacts.Count > 0 || _activation.IdleTimeoutSec <= 0 || !_hasActivityTimestamp)
            return;

        long idleMs = nowMs - _lastActivityMs;
        if (idleMs >= _activation.IdleTimeoutSec * 1000L)
        {
            TransitionMode(OperatingMode.Normal, nowMs, ModeChangeReason.IdleTimeout);
            ClearSingleGesture();
        }
    }

    private void TransitionMode(OperatingMode nextMode, long nowMs, ModeChangeReason reason)
    {
        if (_mode == nextMode)
            return;
        var prev = _mode;
        _mode = nextMode;
        _lastActivityMs = nowMs;
        _hasActivityTimestamp = true;
        _pendingEvents.Add(new ModeChangedEvent(prev, nextMode, reason));
    }

    private void ResetGestureState()
    {
        _contacts.Clear();
        _sequenceActive = false;
        _sequenceContactIds.Clear();
        _sequenceMaxDisplacementMm = 0.0;
        _sequenceDisqualifiedSingleFinger = false;
        ClearSingleGesture();
    }

    private void ClearSingleGesture()
    {
        _singleKind = SingleGestureKind.None;
        _lockedZone = null;
        _candidateZones = [];
        _normalEdgeAxisQualified = false;
        _normalEdgeDisqualified = false;
        _startedInNormalMode = false;
        _currentStroke.Clear();
        _strokePathLengthMm = 0.0;
    }

    private string? GetActiveZoneId()
    {
        if (_lockedZone is null)
            return null;
        if (_startedInNormalMode && !_normalEdgeAxisQualified)
            return null;
        return _lockedZone.Id;
    }

    private EngineOutput BuildOutput()
    {
        bool anyDown = _contacts.Count > 0;
        bool shouldSuppress =
            (_mode == OperatingMode.Active && anyDown) ||
            (_mode == OperatingMode.Normal && _startedInNormalMode && _normalEdgeAxisQualified && anyDown);

        return new EngineOutput(
            _mode,
            anyDown,
            shouldSuppress,
            GetActiveZoneId(),
            _currentStroke.Count > 0 ? _currentStroke.ToArray() : [],
            [],
            _pendingEvents.Count > 0 ? _pendingEvents.ToArray() : []);
    }

    private static double DistanceMm(TouchPoint a, TouchPoint b)
    {
        double dx = b.XMm - a.XMm;
        double dy = b.YMm - a.YMm;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static ActivationConfig CloneActivation(ActivationConfig src) => new()
    {
        FourFingerTap = src.FourFingerTap,
        IdleTimeoutSec = src.IdleTimeoutSec,
        EdgesAlwaysOn = src.EdgesAlwaysOn,
        ToggleHotkey = src.ToggleHotkey
    };
}
