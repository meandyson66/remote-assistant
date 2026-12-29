using System.Runtime.InteropServices;
using System.Text.Json;

namespace RemoteHost;

internal static class InputInjector
{
    private const uint MouseeventfLeftdown = 0x0002;
    private const uint MouseeventfLeftup = 0x0004;
    private const uint MouseeventfRightdown = 0x0008;
    private const uint MouseeventfRightup = 0x0010;
    private const uint MouseeventfMiddledown = 0x0020;
    private const uint MouseeventfMiddleup = 0x0040;
    private const uint MouseeventfWheel = 0x0800;
    private const uint KeyeventfKeyup = 0x0002;
    private const uint KeyeventfExtendedkey = 0x0001;

    private static readonly HashSet<int> ExtendedKeys =
    [
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0xA3, 0xA5
    ];

    private static readonly Dictionary<string, byte> CodeMap = new(StringComparer.Ordinal)
    {
        ["Escape"] = 0x1B, ["Digit1"] = 0x31, ["Digit2"] = 0x32, ["Digit3"] = 0x33, ["Digit4"] = 0x34,
        ["Digit5"] = 0x35, ["Digit6"] = 0x36, ["Digit7"] = 0x37, ["Digit8"] = 0x38, ["Digit9"] = 0x39,
        ["Digit0"] = 0x30, ["Minus"] = 0xBD, ["Equal"] = 0xBB, ["Backspace"] = 0x08, ["Tab"] = 0x09,
        ["KeyQ"] = 0x51, ["KeyW"] = 0x57, ["KeyE"] = 0x45, ["KeyR"] = 0x52, ["KeyT"] = 0x54,
        ["KeyY"] = 0x59, ["KeyU"] = 0x55, ["KeyI"] = 0x49, ["KeyO"] = 0x4F, ["KeyP"] = 0x50,
        ["BracketLeft"] = 0xDB, ["BracketRight"] = 0xDD, ["Enter"] = 0x0D, ["ControlLeft"] = 0xA2,
        ["KeyA"] = 0x41, ["KeyS"] = 0x53, ["KeyD"] = 0x44, ["KeyF"] = 0x46, ["KeyG"] = 0x47,
        ["KeyH"] = 0x48, ["KeyJ"] = 0x4A, ["KeyK"] = 0x4B, ["KeyL"] = 0x4C, ["Semicolon"] = 0xBA,
        ["Quote"] = 0xDE, ["Backquote"] = 0xC0, ["ShiftLeft"] = 0xA0, ["Backslash"] = 0xDC,
        ["KeyZ"] = 0x5A, ["KeyX"] = 0x58, ["KeyC"] = 0x43, ["KeyV"] = 0x56, ["KeyB"] = 0x42,
        ["KeyN"] = 0x4E, ["KeyM"] = 0x4D, ["Comma"] = 0xBC, ["Period"] = 0xBE, ["Slash"] = 0xBF,
        ["ShiftRight"] = 0xA1, ["NumpadMultiply"] = 0x6A, ["AltLeft"] = 0xA4, ["Space"] = 0x20,
        ["CapsLock"] = 0x14, ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73,
        ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77, ["F9"] = 0x78, ["F10"] = 0x79,
        ["NumLock"] = 0x90, ["ScrollLock"] = 0x91, ["Numpad7"] = 0x67, ["Numpad8"] = 0x68,
        ["Numpad9"] = 0x69, ["NumpadSubtract"] = 0x6D, ["Numpad4"] = 0x64, ["Numpad5"] = 0x65,
        ["Numpad6"] = 0x66, ["NumpadAdd"] = 0x6B, ["Numpad1"] = 0x61, ["Numpad2"] = 0x62,
        ["Numpad3"] = 0x63, ["Numpad0"] = 0x60, ["NumpadDecimal"] = 0x6E, ["F11"] = 0x7A, ["F12"] = 0x7B,
        ["ControlRight"] = 0xA3, ["AltRight"] = 0xA5, ["Home"] = 0x24, ["ArrowUp"] = 0x26,
        ["PageUp"] = 0x21, ["ArrowLeft"] = 0x25, ["ArrowRight"] = 0x27, ["End"] = 0x23,
        ["ArrowDown"] = 0x28, ["PageDown"] = 0x22, ["Insert"] = 0x2D, ["Delete"] = 0x2E,
        ["MetaLeft"] = 0x5B, ["MetaRight"] = 0x5C, ["ContextMenu"] = 0x5D, ["NumpadEnter"] = 0x0D,
        ["NumpadDivide"] = 0x6F, ["PrintScreen"] = 0x2C, ["Pause"] = 0x13
    };

    public static void Handle(string json, Rectangle virtualScreen)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var type = root.GetProperty("type").GetString();
        switch (type)
        {
            case "mousemove":
                MoveMouse(root, virtualScreen);
                break;
            case "mousedown":
                MoveMouse(root, virtualScreen);
                MouseButton(root, down: true);
                break;
            case "mouseup":
                MoveMouse(root, virtualScreen);
                MouseButton(root, down: false);
                break;
            case "wheel":
                MoveMouse(root, virtualScreen);
                var delta = root.TryGetProperty("deltaY", out var dy) ? dy.GetDouble() : 0;
                mouse_event(MouseeventfWheel, 0, 0, (uint)(int)(-Math.Sign(delta) * 120), UIntPtr.Zero);
                break;
            case "keydown":
            case "keyup":
                SendKey(root, keyUp: type == "keyup");
                break;
        }
    }

    private static void MoveMouse(JsonElement root, Rectangle virtualScreen)
    {
        if (!root.TryGetProperty("nx", out var nxEl) || !root.TryGetProperty("ny", out var nyEl))
        {
            return;
        }

        var nx = Math.Clamp(nxEl.GetDouble(), 0, 1);
        var ny = Math.Clamp(nyEl.GetDouble(), 0, 1);
        var x = virtualScreen.Left + (int)Math.Round(nx * Math.Max(0, virtualScreen.Width - 1));
        var y = virtualScreen.Top + (int)Math.Round(ny * Math.Max(0, virtualScreen.Height - 1));
        SetCursorPos(x, y);
    }

    private static void MouseButton(JsonElement root, bool down)
    {
        var button = root.TryGetProperty("button", out var btn) ? btn.GetInt32() : 0;
        uint flag = (button, down) switch
        {
            (1, true) => MouseeventfMiddledown,
            (1, false) => MouseeventfMiddleup,
            (2, true) => MouseeventfRightdown,
            (2, false) => MouseeventfRightup,
            (_, true) => MouseeventfLeftdown,
            _ => MouseeventfLeftup
        };
        mouse_event(flag, 0, 0, 0, UIntPtr.Zero);
    }

    private static void SendKey(JsonElement root, bool keyUp)
    {
        var code = root.TryGetProperty("code", out var codeEl) ? codeEl.GetString() ?? "" : "";
        if (!CodeMap.TryGetValue(code, out var vk))
        {
            return;
        }

        uint flags = 0;
        if (ExtendedKeys.Contains(vk))
        {
            flags |= KeyeventfExtendedkey;
        }

        if (keyUp)
        {
            flags |= KeyeventfKeyup;
        }

        keybd_event(vk, 0, flags, UIntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
