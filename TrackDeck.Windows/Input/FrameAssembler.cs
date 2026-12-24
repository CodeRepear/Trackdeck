namespace TrackDeck.Windows.Input;

/// <summary>
/// Assembles multi-report Precision Touchpad frames in parallel, serial, or hybrid mode.
/// Per Microsoft Precision Touchpad spec: in hybrid/serial mode, the first report of a frame
/// carries Contact Count &gt; 0 and subsequent reports of the same frame carry Contact Count = 0.
/// </summary>
public sealed class FrameAssembler
{
    private readonly List<RawTouchContact> _pending = [];
    private int _expectedTotal;
    private int _reportsInFrame;
    private uint _currentScanTime;
    private long _frameIndex;
    private long _incompleteFlushes;

    public long IncompleteFlushes => _incompleteFlushes;

    public bool AddReport(
        uint declaredContactCount,
        uint scanTime,
        IReadOnlyList<RawTouchContact> reportContacts,
        out uint frameScanTime,
        out uint frameDeclaredCount,
        out int reportsInFrame,
        out long frameIndex,
        out List<RawTouchContact> completedContacts,
        out List<RawTouchContact>? flushedIncomplete)
    {
        flushedIncomplete = null;
        frameScanTime = 0;
        frameDeclaredCount = 0;
        reportsInFrame = 0;
        frameIndex = 0;
        completedContacts = [];

        if (declaredContactCount > 0)
        {
            // If a previous frame never received all its contacts, flush it so nothing hangs.
            if (_expectedTotal > 0 && _pending.Count > 0)
            {
                _incompleteFlushes++;
                flushedIncomplete = new List<RawTouchContact>(_pending);
                _pending.Clear();
            }

            _expectedTotal = (int)declaredContactCount;
            _reportsInFrame = 0;
            _currentScanTime = scanTime;
        }
        else if (_expectedTotal == 0)
        {
            // Heartbeat/idle zero-count report with no active frame in progress.
            return false;
        }

        _reportsInFrame++;
        int remaining = _expectedTotal - _pending.Count;
        int take = Math.Min(remaining, reportContacts.Count);
        for (int i = 0; i < take; i++)
        {
            _pending.Add(reportContacts[i]);
        }

        if (_pending.Count >= _expectedTotal)
        {
            _frameIndex++;
            frameIndex = _frameIndex;
            frameScanTime = _currentScanTime;
            frameDeclaredCount = (uint)_expectedTotal;
            reportsInFrame = _reportsInFrame;
            completedContacts = new List<RawTouchContact>(_pending);

            _pending.Clear();
            _expectedTotal = 0;
            _reportsInFrame = 0;
            return true;
        }

        return false;
    }

    public void Reset()
    {
        _pending.Clear();
        _expectedTotal = 0;
        _reportsInFrame = 0;
        _currentScanTime = 0;
    }
}
