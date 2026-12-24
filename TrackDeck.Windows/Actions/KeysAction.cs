using System.Runtime.InteropServices;

namespace TrackDeck.Windows.Actions;

/// <summary>
/// Sends keyboard chords and single virtual keys via Win32 SendInput.
/// Note: Without elevation, Windows UIPI blocks synthesized input to elevated windows.
/// </summary>
public sealed class KeysAction(string chord) : IAction
{
    public ActionResult Execute()
    {
        if (!TryParseChord(chord, out var keys))
            return new ActionResult(false, $"Invalid key chord: {chord}", Kind: "error");

        var inputs = new INPUT[keys.Count * 2];
        int idx = 0;

        foreach (var vk in keys)
        {
            inputs[idx++] = CreateKeyInput(vk, keyUp: false);
        }

        for (int i = keys.Count - 1; i >= 0; i--)
        {
            inputs[idx++] = CreateKeyInput(keys[i], keyUp: true);
        }

        int cbSize = Marshal.SizeOf<INPUT>();
        uint sent = SendInput((uint)inputs.Length, inputs, cbSize);
        if (sent != inputs.Length)
            return new ActionResult(false, $"SendInput sent {sent}/{inputs.Length} (target window may be elevated)", Kind: "error");

        return new ActionResult(true, chord, Kind: "keys");
    }

    public static ActionResult SendSingleVirtualKey(ushort vk, string label, string kind = "keys")
    {
        var inputs = new[]
        {
            CreateKeyInput(vk, keyUp: false),
            CreateKeyInput(vk, keyUp: true)
        };
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent != inputs.Length)
            return new ActionResult(false, $"SendInput failed for {label}", Kind: "error");
        return new ActionResult(true, label, Kind: kind);
    }

    public static bool TryParseChord(string chord, out List<ushort> virtualKeys)
    {
        virtualKeys = [];
        if (string.IsNullOrWhiteSpace(chord))
            return false;

        var parts = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
            return false;

        foreach (var part in parts)
        {
            if (!TryParseKeyToken(part, out ushort vk))
                return false;
            virtualKeys.Add(vk);
        }

        return true;
    }

    public static bool TryParseKeyToken(string token, out ushort vk)
    {
        string t = token.Trim().ToUpperInvariant();
        vk = t switch
        {
            "WIN" or "LWIN" or "META" or "SUPER" => 0x5B,
            "RWIN" => 0x5C,
            "CTRL" or "CONTROL" or "LCTRL" => 0xA2,
            "RCTRL" => 0xA3,
            "SHIFT" or "LSHIFT" => 0xA0,
            "RSHIFT" => 0xA1,
            "ALT" or "LALT" => 0xA4,
            "RALT" => 0xA5,
            "ENTER" or "RETURN" => 0x0D,
            "ESC" or "ESCAPE" => 0x1B,
            "SPACE" => 0x20,
            "TAB" => 0x09,
            "BACKSPACE" or "BACK" => 0x08,
            "DELETE" or "DEL" => 0x2E,
            "INSERT" or "INS" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            "PRINTSCREEN" or "PRTSC" => 0x2C,
            _ => 0
        };

        if (vk != 0)
            return true;

        if (t.Length == 1)
        {
            char c = t[0];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                vk = c;
                return true;
            }
        }

        if (t.StartsWith('F') && int.TryParse(t[1..], out int fNum) && fNum is >= 1 and <= 24)
        {
            vk = (ushort)(0x6F + fNum);
            return true;
        }

        return false;
    }

    private static INPUT CreateKeyInput(ushort vk, bool keyUp)
    {
        uint flags = 0;
        if (IsExtendedKey(vk))
            flags |= KEYEVENTF_EXTENDEDKEY;
        if (keyUp)
            flags |= KEYEVENTF_KEYUP;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = 0,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = 0
            }
        };
    }

    private static bool IsExtendedKey(ushort vk) => vk is
        0x5B or 0x5C or // LWIN, RWIN
        0xA3 or 0xA5 or // RCONTROL, RMENU
        0x21 or 0x22 or 0x23 or 0x24 or // PGUP, PGDN, END, HOME
        0x25 or 0x26 or 0x27 or 0x28 or // Arrows
        0x2D or 0x2E or 0x2C; // INS, DEL, SNAPSHOT

    internal const uint INPUT_KEYBOARD = 1;
    internal const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    internal const uint KEYEVENTF_KEYUP = 0x0002;

    // x64 sizeof(INPUT) = 40 bytes (type(4) + pad(4) + union(32)).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    internal struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint cInputs, [In] INPUT[] pInputs, int cbSize);
}
