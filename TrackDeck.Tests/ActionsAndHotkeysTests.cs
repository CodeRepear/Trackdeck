using System.Runtime.InteropServices;
using TrackDeck.Windows.Actions;
using TrackDeck.Windows.Input;
using Xunit;

namespace TrackDeck.Tests;

public sealed class ActionsAndHotkeysTests
{
    [Fact]
    public void InputStruct_IsExactX64Size40Bytes()
    {
        Assert.Equal(40, Marshal.SizeOf<KeysAction.INPUT>());
    }

    [Fact]
    public void ParseChord_WinShiftS_ReturnsExpectedVirtualKeys()
    {
        Assert.True(KeysAction.TryParseChord("Win+Shift+S", out var vks));
        Assert.Equal([0x5B, 0xA0, (ushort)'S'], vks);
    }

    [Fact]
    public void ParseHotkey_EmergencyChord_ReturnsExpectedModifiersAndVk()
    {
        Assert.True(GlobalHotkeyManager.TryParseHotkey("Ctrl+Alt+Shift+T", out uint mods, out uint vk));
        Assert.Equal(0x0002u | 0x0001u | 0x0004u, mods);
        Assert.Equal((uint)'T', vk);
    }

    [Fact]
    public void LaunchAction_ResolveExecutablePath_TrimsQuotesAndNonLnk()
    {
        Assert.Equal(@"C:\Program Files\App\app.exe", LaunchAction.ResolveExecutablePath(" \"C:\\Program Files\\App\\app.exe\" "));
        Assert.Equal("chrome.exe", LaunchAction.ResolveExecutablePath("chrome.exe"));
    }
}
