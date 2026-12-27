namespace MapleGlass;

public readonly record struct HotkeySpec(uint Modifiers, Keys Key)
{
    public bool IsEmpty => Key == Keys.None;

    public bool IsSafeGlobalBinding()
    {
        if (Key == Keys.None)
            return false;

        // Require at least one modifier unless using a Function key (F1-F12), so plain typing keys cannot be hijacked.
        bool isFunctionKey = Key >= Keys.F1 && Key <= Keys.F12;
        return Modifiers != 0 || isFunctionKey;
    }

    public string ToDisplayString()
    {
        if (IsEmpty)
            return "停用";

        var parts = new List<string>(4);
        if ((Modifiers & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((Modifiers & Win32.MOD_ALT) != 0) parts.Add("Alt");
        if ((Modifiers & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
        parts.Add(FormatKeyName(Key));
        return string.Join("+", parts);
    }

    public static string FormatKeyName(Keys key) => key switch
    {
        Keys.OemOpenBrackets => "[",
        Keys.OemCloseBrackets => "]",
        Keys.OemMinus => "-",
        Keys.Oemplus => "=",
        Keys.Oemtilde => "`",
        Keys.OemPipe => "\\",
        Keys.OemSemicolon => ";",
        Keys.OemQuotes => "'",
        Keys.Oemcomma => ",",
        Keys.OemPeriod => ".",
        Keys.OemQuestion => "/",
        >= Keys.D0 and <= Keys.D9 => ((char)('0' + (key - Keys.D0))).ToString(),
        _ => key.ToString()
    };

    public static bool TryParse(string? raw, out HotkeySpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string trimmed = raw.Trim();
        if (trimmed.Equals("None", StringComparison.OrdinalIgnoreCase) || trimmed == "停用")
        {
            spec = new HotkeySpec(0, Keys.None);
            return true;
        }

        string[] tokens = trimmed.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return false;

        uint mods = 0;
        Keys mainKey = Keys.None;

        foreach (string token in tokens)
        {
            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || token.Equals("Control", StringComparison.OrdinalIgnoreCase))
                mods |= Win32.MOD_CONTROL;
            else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                mods |= Win32.MOD_ALT;
            else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                mods |= Win32.MOD_SHIFT;
            else if (TryParseKeyToken(token, out Keys parsedKey))
                mainKey = parsedKey;
            else
                return false;
        }

        var candidate = new HotkeySpec(mods, mainKey);
        if (!candidate.IsSafeGlobalBinding())
            return false;

        spec = candidate;
        return true;
    }

    public static HotkeySpec FromKeyData(Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        if (code is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
            or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey
            or Keys.Menu or Keys.LMenu or Keys.RMenu
            or Keys.LWin or Keys.RWin or Keys.None)
            return default;

        uint mods = 0;
        if ((keyData & Keys.Control) != 0) mods |= Win32.MOD_CONTROL;
        if ((keyData & Keys.Alt) != 0) mods |= Win32.MOD_ALT;
        if ((keyData & Keys.Shift) != 0) mods |= Win32.MOD_SHIFT;

        var candidate = new HotkeySpec(mods, code);
        return candidate.IsSafeGlobalBinding() ? candidate : default;
    }

    private static bool TryParseKeyToken(string token, out Keys key)
    {
        key = token switch
        {
            "[" => Keys.OemOpenBrackets,
            "]" => Keys.OemCloseBrackets,
            "-" => Keys.OemMinus,
            "=" => Keys.Oemplus,
            "`" => Keys.Oemtilde,
            "\\" => Keys.OemPipe,
            ";" => Keys.OemSemicolon,
            "'" => Keys.OemQuotes,
            "," => Keys.Oemcomma,
            "." => Keys.OemPeriod,
            "/" => Keys.OemQuestion,
            _ when token.Length == 1 && token[0] is >= '0' and <= '9' => Keys.D0 + (token[0] - '0'),
            _ => Keys.None
        };
        if (key != Keys.None)
            return true;

        return Enum.TryParse(token, ignoreCase: true, out key) && key != Keys.None;
    }
}

public sealed record HotkeyActionDef(
    string Id,
    int Win32Id,
    string DisplayName,
    string DefaultBinding,
    string[] FallbackBindings);

public static class HotkeyCatalog
{
    public const string ActionLock = "lock";
    public const string ActionHide = "hide";
    public const string ActionMini = "mini";
    public const string ActionOpacityDown = "opacityDown";
    public const string ActionOpacityUp = "opacityUp";
    public const string ActionTimers = "timers";

    public static readonly IReadOnlyList<HotkeyActionDef> Actions =
    [
        new(ActionLock, 101, "穿透鎖定／解鎖", "Ctrl+Alt+L", ["Ctrl+Shift+F9", "Alt+F9", "Ctrl+Alt+F9"]),
        new(ActionHide, 102, "一鍵隱藏／顯示", "Ctrl+Shift+H", ["Ctrl+Alt+H", "Ctrl+Shift+F10", "Alt+F10"]),
        new(ActionMini, 103, "純畫面極簡模式", "Ctrl+Shift+M", ["Ctrl+Alt+M", "Ctrl+Shift+F11", "Alt+F11"]),
        new(ActionOpacityDown, 104, "降低透明度", "Ctrl+Shift+[", ["Ctrl+Alt+[", "Ctrl+Alt+PageDown"]),
        new(ActionOpacityUp, 105, "提高透明度", "Ctrl+Shift+]", ["Ctrl+Alt+]", "Ctrl+Alt+PageUp"]),
        new(ActionTimers, 106, "技能計時 開始／暫停", "Ctrl+Shift+T", ["Ctrl+Alt+T", "Ctrl+Shift+F12", "Alt+F12"])
    ];

    public static Dictionary<string, string> CreateDefaults() =>
        Actions.ToDictionary(a => a.Id, a => a.DefaultBinding, StringComparer.OrdinalIgnoreCase);
}
