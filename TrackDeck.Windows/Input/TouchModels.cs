namespace TrackDeck.Windows.Input;

/// <summary>
/// A single finger contact extracted from a Precision Touchpad HID report.
/// </summary>
public readonly record struct RawTouchContact(
    uint ContactId,
    bool TipSwitch,
    bool Confidence,
    int RawX,
    int RawY,
    double X,
    double Y,
    double XMm,
    double YMm,
    ushort LinkCollection);

/// <summary>
/// A complete frame assembled across one or more HID input reports
/// (supporting parallel, serial, and hybrid reporting modes).
/// </summary>
public sealed record RawTouchFrame(
    nint DeviceHandle,
    long FrameIndex,
    long TimestampMs,
    uint ScanTime,
    uint DeclaredContactCount,
    int ReportsInFrame,
    double PadWidthMm,
    double PadHeightMm,
    IReadOnlyList<RawTouchContact> Contacts);

public sealed record TouchDeviceInfo(
    nint DeviceHandle,
    string DevicePath,
    uint VendorId,
    uint ProductId,
    uint VersionNumber,
    ushort UsagePage,
    ushort Usage,
    ushort InputReportByteLength,
    double WidthMm,
    double HeightMm,
    string UnitsSummary,
    int FingerCollectionCount,
    int LogicalMinX,
    int LogicalMaxX,
    int LogicalMinY,
    int LogicalMaxY,
    int PhysicalMinX,
    int PhysicalMaxX,
    int PhysicalMinY,
    int PhysicalMaxY);
