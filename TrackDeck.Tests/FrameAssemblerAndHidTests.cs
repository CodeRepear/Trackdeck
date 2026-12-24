using TrackDeck.Windows.Input;
using Xunit;

namespace TrackDeck.Tests;

public sealed class FrameAssemblerAndHidTests
{
    private static RawTouchContact Contact(uint id, bool tip = true) =>
        new(id, tip, true, 0, 0, 0.5, 0.5, 61.0, 38.5, 1);

    [Fact]
    public void HybridSerialMode_FourReportsAssembleOneFrame()
    {
        var assembler = new FrameAssembler();

        Assert.False(assembler.AddReport(4, 1000, [Contact(0)], out _, out _, out _, out _, out _, out _));
        Assert.False(assembler.AddReport(0, 1000, [Contact(1)], out _, out _, out _, out _, out _, out _));
        Assert.False(assembler.AddReport(0, 1000, [Contact(2)], out _, out _, out _, out _, out _, out _));
        Assert.True(assembler.AddReport(0, 1000, [Contact(3)], out uint st, out uint cnt, out int reps, out long idx, out var contacts, out _));

        Assert.Equal(1000u, st);
        Assert.Equal(4u, cnt);
        Assert.Equal(4, reps);
        Assert.Equal(1, idx);
        Assert.Equal([0u, 1u, 2u, 3u], contacts.Select(c => c.ContactId).ToArray());
    }

    [Fact]
    public void IdleZeroCountReport_IsIgnored()
    {
        var assembler = new FrameAssembler();
        Assert.False(assembler.AddReport(0, 500, [Contact(0)], out _, out _, out _, out _, out _, out _));
        Assert.Equal(0, assembler.IncompleteFlushes);
    }

    [Fact]
    public void InterruptedFrame_FlushesAndStartsNextFrame()
    {
        var assembler = new FrameAssembler();

        Assert.False(assembler.AddReport(3, 100, [Contact(0)], out _, out _, out _, out _, out _, out _));
        Assert.True(assembler.AddReport(1, 200, [Contact(9)], out uint st, out uint cnt, out int reps, out _, out var contacts, out var flushed));

        Assert.Equal(1, assembler.IncompleteFlushes);
        Assert.NotNull(flushed);
        Assert.Single(flushed);
        Assert.Equal(200u, st);
        Assert.Equal(1u, cnt);
        Assert.Equal(1, reps);
        Assert.Equal(9u, contacts[0].ContactId);
    }

    [Theory]
    [InlineData(0x11u, 0x0Du, 0, 12200, 122.0)] // SI cm * 10^-3 (real ELAN touchpad)
    [InlineData(0x11u, 0x0Eu, 0, 1200, 120.0)]  // SI cm * 10^-2
    [InlineData(0x13u, 0x0Eu, 0, 400, 101.6)]   // English inch * 10^-2 (MS Learn sample)
    public void ComputePhysicalSizeMm_HandlesSiAndEnglishUnits(uint units, uint expRaw, int pMin, int pMax, double expectedMm)
    {
        double mm = HidTouchDevice.ComputePhysicalSizeMm(units, expRaw, pMin, pMax, 0, 1000);
        Assert.Equal(expectedMm, mm, precision: 3);
    }
}
