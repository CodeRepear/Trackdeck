using System.Runtime.InteropServices;
using TrackDeck.Windows.Native;
using static TrackDeck.Windows.Native.Win32Native;

namespace TrackDeck.Windows.Input;

/// <summary>
/// Holds cached HID preparsed data, axis ranges/units, and link collections for a single
/// Precision Touchpad raw input device handle.
/// </summary>
internal sealed class HidTouchDevice : IDisposable
{
    private readonly nint _preparsedData;
    private bool _disposed;

    private readonly ushort _contactCountLinkCollection;
    private readonly bool _hasContactCount;
    private readonly ushort _scanTimeLinkCollection;
    private readonly bool _hasScanTime;

    private readonly FingerCollectionMeta[] _fingerCollections;
    private readonly ushort[] _buttonUsageScratch = new ushort[64];
    private readonly FrameAssembler _assembler = new();

    public nint DeviceHandle { get; }
    public TouchDeviceInfo Info { get; }
    public long IncompleteFrameFlushes => _assembler.IncompleteFlushes;

    private readonly record struct AxisMeta(
        int LogicalMin,
        int LogicalMax,
        int PhysicalMin,
        int PhysicalMax,
        uint Units,
        uint UnitsExp,
        double PhysicalSizeMm);

    private readonly record struct FingerCollectionMeta(
        ushort LinkCollection,
        AxisMeta X,
        AxisMeta Y);

    private HidTouchDevice(
        nint deviceHandle,
        nint preparsedData,
        TouchDeviceInfo info,
        ushort contactCountLinkCollection,
        bool hasContactCount,
        ushort scanTimeLinkCollection,
        bool hasScanTime,
        FingerCollectionMeta[] fingerCollections)
    {
        DeviceHandle = deviceHandle;
        _preparsedData = preparsedData;
        Info = info;
        _contactCountLinkCollection = contactCountLinkCollection;
        _hasContactCount = hasContactCount;
        _scanTimeLinkCollection = scanTimeLinkCollection;
        _hasScanTime = hasScanTime;
        _fingerCollections = fingerCollections;
    }

    public static HidTouchDevice? TryCreate(nint hDevice, Action<string>? log = null)
    {
        // Query RID_DEVICE_INFO to verify UsagePage 0x0D / Usage 0x05.
        uint infoSize = (uint)Marshal.SizeOf<RID_DEVICE_INFO>();
        nint infoPtr = Marshal.AllocHGlobal((int)infoSize);
        RID_DEVICE_INFO deviceInfo;
        try
        {
            Marshal.WriteInt32(infoPtr, 0, (int)infoSize);
            uint res = GetRawInputDeviceInfoW(hDevice, RIDI_DEVICEINFO, infoPtr, ref infoSize);
            if (res == uint.MaxValue)
                return null;
            deviceInfo = Marshal.PtrToStructure<RID_DEVICE_INFO>(infoPtr);
        }
        finally
        {
            Marshal.FreeHGlobal(infoPtr);
        }

        if (deviceInfo.dwType != RIM_TYPEHID ||
            deviceInfo.hid.usUsagePage != HID_USAGE_PAGE_DIGITIZER ||
            deviceInfo.hid.usUsage != HID_USAGE_DIGITIZER_TOUCH_PAD)
        {
            return null;
        }

        string devicePath = GetDeviceName(hDevice);

        // Fetch preparsed data.
        uint preparsedSize = 0;
        if (GetRawInputDeviceInfoW(hDevice, RIDI_PREPARSEDDATA, nint.Zero, ref preparsedSize) != 0 ||
            preparsedSize == 0)
        {
            log?.Invoke($"[HID] Failed to get preparsed data size for {devicePath}");
            return null;
        }

        nint preparsed = Marshal.AllocHGlobal((int)preparsedSize);
        try
        {
            uint read = GetRawInputDeviceInfoW(hDevice, RIDI_PREPARSEDDATA, preparsed, ref preparsedSize);
            if (read == uint.MaxValue)
            {
                Marshal.FreeHGlobal(preparsed);
                log?.Invoke($"[HID] Failed to read preparsed data for {devicePath}");
                return null;
            }

            int status = HidP_GetCaps(preparsed, out HIDP_CAPS caps);
            if (status != HIDP_STATUS_SUCCESS)
            {
                Marshal.FreeHGlobal(preparsed);
                log?.Invoke($"[HID] HidP_GetCaps failed: 0x{status:X8}");
                return null;
            }

            uint linkCount = caps.NumberLinkCollectionNodes;
            var linkNodes = new HIDP_LINK_COLLECTION_NODE[linkCount];
            if (linkCount > 0)
            {
                status = HidP_GetLinkCollectionNodes(linkNodes, ref linkCount, preparsed);
                if (status != HIDP_STATUS_SUCCESS)
                {
                    Marshal.FreeHGlobal(preparsed);
                    log?.Invoke($"[HID] HidP_GetLinkCollectionNodes failed: 0x{status:X8}");
                    return null;
                }
            }

            ushort valueCapsLen = caps.NumberInputValueCaps;
            var valueCaps = new HIDP_VALUE_CAPS[valueCapsLen];
            if (valueCapsLen > 0)
            {
                status = HidP_GetValueCaps(HIDP_REPORT_TYPE.HidP_Input, valueCaps, ref valueCapsLen, preparsed);
                if (status != HIDP_STATUS_SUCCESS)
                {
                    Marshal.FreeHGlobal(preparsed);
                    log?.Invoke($"[HID] HidP_GetValueCaps failed: 0x{status:X8}");
                    return null;
                }
            }

            bool hasContactCount = false;
            ushort contactCountLc = 0;
            bool hasScanTime = false;
            ushort scanTimeLc = 0;

            var xCapsByLc = new Dictionary<ushort, HIDP_VALUE_CAPS>();
            var yCapsByLc = new Dictionary<ushort, HIDP_VALUE_CAPS>();
            var contactIdLcs = new HashSet<ushort>();

            for (int i = 0; i < valueCapsLen; i++)
            {
                ref readonly var vc = ref valueCaps[i];
                ushort lc = vc.LinkCollection;

                if (MatchesUsage(vc, HID_USAGE_PAGE_DIGITIZER, HID_USAGE_DIGITIZER_CONTACT_COUNT))
                {
                    hasContactCount = true;
                    contactCountLc = lc;
                }
                else if (MatchesUsage(vc, HID_USAGE_PAGE_DIGITIZER, HID_USAGE_DIGITIZER_SCAN_TIME))
                {
                    hasScanTime = true;
                    scanTimeLc = lc;
                }
                else if (MatchesUsage(vc, HID_USAGE_PAGE_DIGITIZER, HID_USAGE_DIGITIZER_CONTACT_ID))
                {
                    contactIdLcs.Add(lc);
                }
                else if (MatchesUsage(vc, HID_USAGE_PAGE_GENERIC, HID_USAGE_GENERIC_X))
                {
                    xCapsByLc[lc] = vc;
                }
                else if (MatchesUsage(vc, HID_USAGE_PAGE_GENERIC, HID_USAGE_GENERIC_Y))
                {
                    yCapsByLc[lc] = vc;
                }
            }

            // Collect Finger (0x0D / 0x22) link collections in descriptor order.
            var fingerList = new List<FingerCollectionMeta>();
            for (ushort lc = 0; lc < linkCount; lc++)
            {
                bool isFingerNode =
                    linkNodes[lc].LinkUsagePage == HID_USAGE_PAGE_DIGITIZER &&
                    linkNodes[lc].LinkUsage == HID_USAGE_DIGITIZER_FINGER;

                if (isFingerNode &&
                    xCapsByLc.TryGetValue(lc, out var xvc) &&
                    yCapsByLc.TryGetValue(lc, out var yvc))
                {
                    fingerList.Add(new FingerCollectionMeta(
                        lc,
                        BuildAxisMeta(xvc),
                        BuildAxisMeta(yvc)));
                }
            }

            // Fallback if vendor omitted 0x22 usage on finger nodes but exposed Contact ID + X + Y per collection.
            if (fingerList.Count == 0)
            {
                foreach (ushort lc in contactIdLcs.OrderBy(x => x))
                {
                    if (xCapsByLc.TryGetValue(lc, out var xvc) &&
                        yCapsByLc.TryGetValue(lc, out var yvc))
                    {
                        fingerList.Add(new FingerCollectionMeta(
                            lc,
                            BuildAxisMeta(xvc),
                            BuildAxisMeta(yvc)));
                    }
                }
            }

            if (fingerList.Count == 0)
            {
                Marshal.FreeHGlobal(preparsed);
                log?.Invoke($"[HID] No finger link collections with X/Y found for {devicePath}");
                return null;
            }

            var firstX = fingerList[0].X;
            var firstY = fingerList[0].Y;
            string unitsSummary = $"X: {DescribeUnits(firstX.Units, firstX.UnitsExp)} ({firstX.PhysicalSizeMm:F1} mm), " +
                                  $"Y: {DescribeUnits(firstY.Units, firstY.UnitsExp)} ({firstY.PhysicalSizeMm:F1} mm)";

            var touchInfo = new TouchDeviceInfo(
                hDevice,
                devicePath,
                deviceInfo.hid.dwVendorId,
                deviceInfo.hid.dwProductId,
                deviceInfo.hid.dwVersionNumber,
                deviceInfo.hid.usUsagePage,
                deviceInfo.hid.usUsage,
                caps.InputReportByteLength,
                firstX.PhysicalSizeMm,
                firstY.PhysicalSizeMm,
                unitsSummary,
                fingerList.Count,
                firstX.LogicalMin,
                firstX.LogicalMax,
                firstY.LogicalMin,
                firstY.LogicalMax,
                firstX.PhysicalMin,
                firstX.PhysicalMax,
                firstY.PhysicalMin,
                firstY.PhysicalMax);

            return new HidTouchDevice(
                hDevice,
                preparsed,
                touchInfo,
                contactCountLc,
                hasContactCount,
                scanTimeLc,
                hasScanTime,
                fingerList.ToArray());
        }
        catch
        {
            Marshal.FreeHGlobal(preparsed);
            throw;
        }
    }

    public RawTouchFrame? ProcessReport(nint reportPtr, uint reportLength, long timestampMs)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        uint contactCount = 0;
        if (_hasContactCount)
        {
            if (HidP_GetUsageValue(
                    HIDP_REPORT_TYPE.HidP_Input,
                    HID_USAGE_PAGE_DIGITIZER,
                    _contactCountLinkCollection,
                    HID_USAGE_DIGITIZER_CONTACT_COUNT,
                    out contactCount,
                    _preparsedData,
                    reportPtr,
                    reportLength) != HIDP_STATUS_SUCCESS)
            {
                return null;
            }
        }

        uint scanTime = 0;
        if (_hasScanTime)
        {
            HidP_GetUsageValue(
                HIDP_REPORT_TYPE.HidP_Input,
                HID_USAGE_PAGE_DIGITIZER,
                _scanTimeLinkCollection,
                HID_USAGE_DIGITIZER_SCAN_TIME,
                out scanTime,
                _preparsedData,
                reportPtr,
                reportLength);
        }

        var reportContacts = new List<RawTouchContact>(_fingerCollections.Length);

        foreach (var fc in _fingerCollections)
        {
            if (HidP_GetUsageValue(
                    HIDP_REPORT_TYPE.HidP_Input,
                    HID_USAGE_PAGE_DIGITIZER,
                    fc.LinkCollection,
                    HID_USAGE_DIGITIZER_CONTACT_ID,
                    out uint contactId,
                    _preparsedData,
                    reportPtr,
                    reportLength) != HIDP_STATUS_SUCCESS)
            {
                continue;
            }

            if (HidP_GetUsageValue(
                    HIDP_REPORT_TYPE.HidP_Input,
                    HID_USAGE_PAGE_GENERIC,
                    fc.LinkCollection,
                    HID_USAGE_GENERIC_X,
                    out uint rawXUnsigned,
                    _preparsedData,
                    reportPtr,
                    reportLength) != HIDP_STATUS_SUCCESS)
            {
                continue;
            }

            if (HidP_GetUsageValue(
                    HIDP_REPORT_TYPE.HidP_Input,
                    HID_USAGE_PAGE_GENERIC,
                    fc.LinkCollection,
                    HID_USAGE_GENERIC_Y,
                    out uint rawYUnsigned,
                    _preparsedData,
                    reportPtr,
                    reportLength) != HIDP_STATUS_SUCCESS)
            {
                continue;
            }

            uint usageLen = (uint)_buttonUsageScratch.Length;
            bool tipSwitch = false;
            bool confidence = false;

            int btnStatus = HidP_GetUsages(
                HIDP_REPORT_TYPE.HidP_Input,
                HID_USAGE_PAGE_DIGITIZER,
                fc.LinkCollection,
                _buttonUsageScratch,
                ref usageLen,
                _preparsedData,
                reportPtr,
                reportLength);

            if (btnStatus == HIDP_STATUS_SUCCESS)
            {
                for (int i = 0; i < usageLen; i++)
                {
                    ushort u = _buttonUsageScratch[i];
                    if (u == HID_USAGE_DIGITIZER_TIP_SWITCH)
                        tipSwitch = true;
                    else if (u == HID_USAGE_DIGITIZER_CONFIDENCE)
                        confidence = true;
                }
            }

            int rawX = unchecked((int)rawXUnsigned);
            int rawY = unchecked((int)rawYUnsigned);

            double xNorm = Normalize(rawX, fc.X.LogicalMin, fc.X.LogicalMax);
            double yNorm = Normalize(rawY, fc.Y.LogicalMin, fc.Y.LogicalMax);

            reportContacts.Add(new RawTouchContact(
                ContactId: contactId,
                TipSwitch: tipSwitch,
                Confidence: confidence,
                RawX: rawX,
                RawY: rawY,
                X: xNorm,
                Y: yNorm,
                XMm: xNorm * fc.X.PhysicalSizeMm,
                YMm: yNorm * fc.Y.PhysicalSizeMm,
                LinkCollection: fc.LinkCollection));
        }

        // If device omits Contact Count (unlikely for Precision Touchpad), emit immediately.
        if (!_hasContactCount)
        {
            return new RawTouchFrame(
                DeviceHandle,
                0,
                timestampMs,
                scanTime,
                (uint)reportContacts.Count,
                1,
                Info.WidthMm,
                Info.HeightMm,
                reportContacts);
        }

        if (_assembler.AddReport(
                contactCount,
                scanTime,
                reportContacts,
                out uint frameScanTime,
                out uint frameDeclaredCount,
                out int reportsInFrame,
                out long frameIndex,
                out List<RawTouchContact> completed,
                out _))
        {
            return new RawTouchFrame(
                DeviceHandle,
                frameIndex,
                timestampMs,
                frameScanTime,
                frameDeclaredCount,
                reportsInFrame,
                Info.WidthMm,
                Info.HeightMm,
                completed);
        }

        return null;
    }

    private static bool MatchesUsage(in HIDP_VALUE_CAPS vc, ushort usagePage, ushort usage)
    {
        if (vc.UsagePage != usagePage)
            return false;

        if (vc.IsRange != 0)
            return usage >= vc.RangeUsageMin && usage <= vc.RangeUsageMax;

        return vc.NotRangeUsage == usage;
    }

    private static AxisMeta BuildAxisMeta(in HIDP_VALUE_CAPS vc)
    {
        double sizeMm = ComputePhysicalSizeMm(vc.Units, vc.UnitsExp, vc.PhysicalMin, vc.PhysicalMax, vc.LogicalMin, vc.LogicalMax);
        return new AxisMeta(
            vc.LogicalMin,
            vc.LogicalMax,
            vc.PhysicalMin,
            vc.PhysicalMax,
            vc.Units,
            vc.UnitsExp,
            sizeMm);
    }

    public static double ComputePhysicalSizeMm(
        uint units,
        uint unitsExpRaw,
        int physicalMin,
        int physicalMax,
        int logicalMin,
        int logicalMax)
    {
        // Per USB HID spec 6.2.2.7:
        // Unit Exponent is a 4-bit signed two's complement nibble (0x0..0x7 = 0..+7, 0x8..0xF = -8..-1).
        int expNibble = (int)(unitsExpRaw & 0x0F);
        int exp = expNibble > 7 ? expNibble - 16 : expNibble;
        double scale = Math.Pow(10.0, exp);

        // Per USB HID spec 6.2.2.7:
        // Nibble 0 = unit system (0x1 = SI Linear, 0x3 = English Linear).
        // Nibble 1 = length exponent (expected 1 for linear length).
        uint system = units & 0x0F;
        uint lengthNibble = (units >> 4) & 0x0F;

        double factorToMm = (system, lengthNibble) switch
        {
            (0x1, 0x1) => 10.0,  // SI Linear centimeters -> mm
            (0x3, 0x1) => 25.4,  // English Linear inches -> mm
            _ => 0.0
        };

        int range = physicalMax > physicalMin
            ? physicalMax - physicalMin
            : logicalMax - logicalMin;

        if (factorToMm <= 0.0 || range <= 0)
            return 0.0;

        return range * scale * factorToMm;
    }

    private static string DescribeUnits(uint units, uint unitsExpRaw)
    {
        int expNibble = (int)(unitsExpRaw & 0x0F);
        int exp = expNibble > 7 ? expNibble - 16 : expNibble;
        uint system = units & 0x0F;
        uint lengthNibble = (units >> 4) & 0x0F;

        string unitName = (system, lengthNibble) switch
        {
            (0x1, 0x1) => "cm",
            (0x3, 0x1) => "in",
            _ => $"raw(0x{units:X})"
        };

        return $"{unitName} * 10^{exp}";
    }

    private static double Normalize(int value, int min, int max)
    {
        if (max <= min)
            return 0.0;
        double norm = (value - min) / (double)(max - min);
        return Math.Clamp(norm, 0.0, 1.0);
    }

    private static string GetDeviceName(nint hDevice)
    {
        uint charCount = 0;
        GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, nint.Zero, ref charCount);
        if (charCount == 0)
            return string.Empty;

        int byteCount = (int)((charCount + 1) * sizeof(char));
        nint buffer = Marshal.AllocHGlobal(byteCount);
        try
        {
            uint res = GetRawInputDeviceInfoW(hDevice, RIDI_DEVICENAME, buffer, ref charCount);
            if (res == uint.MaxValue)
                return string.Empty;
            return Marshal.PtrToStringUni(buffer) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Marshal.FreeHGlobal(_preparsedData);
    }
}
