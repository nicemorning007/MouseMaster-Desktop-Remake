using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using VirtualKey = System.Windows.Forms.Keys;

namespace MouseMaster.Windows.Configuration;

internal enum HintSource { Vision, Narrow, Accessibility, Grid }

internal enum Command
{
    Up, Left, Down, Right, LeftButton, RightButton, MiddleButton, Drag,
    Scroll, Fast, Grid, Hints, Recursive, Controls, Screen, Quit, SelectText, Forward, Back
}

internal sealed record Preferences
{
    public static readonly string[] Names = [
        "向上", "向左", "向下", "向右", "左键", "右键", "中键", "锁定 / 释放左键",
        "滚动修饰键", "加速", "四宫格", "字母网格", "九宫格", "控件提示", "切换屏幕", "退出控制", "快速选字",
        "鼠标前进", "鼠标后退"
    ];
    // Append choices to preserve the modifier indices stored by earlier versions.
    public static readonly string[] Modifiers = ["Alt", "Ctrl + Alt", "Ctrl + Shift", "Alt + Shift",
        "Win", "Win + Ctrl", "Win + Alt", "Win + Shift", "Win + Ctrl + Shift", "Win + Ctrl + Alt", "Win + Alt + Shift"];
    public static readonly uint[] ModifierCodes = [1, 3, 6, 5, 8, 10, 9, 12, 14, 11, 13];
    public static readonly IReadOnlyDictionary<uint, string> PauseModifiers = new Dictionary<uint, string>
    {
        [0] = "无", [1] = "Alt", [2] = "Ctrl", [3] = "Ctrl + Alt", [6] = "Ctrl + Shift",
        [5] = "Alt + Shift", [8] = "Win", [10] = "Win + Ctrl", [9] = "Win + Alt"
    };
    public static readonly IReadOnlyDictionary<int, string> PauseKeys = BuildPauseKeys();
    public static readonly string[] HintSources = ["视觉", "精确视觉", "Windows UIA", "字母网格"];
    public const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string HintKeys = "QWERTASDFGZXCVBYUIOPHJKLNM";
    public static readonly IReadOnlyDictionary<int, string> PrecisionKeys = BuildPrecisionKeys();
    public static readonly IReadOnlyDictionary<int, string> CharacterKeys = PrecisionKeys
        .Where(pair => pair.Key != (int)VirtualKey.CapsLock).ToDictionary();

    private static Dictionary<int, string> BuildPauseKeys()
    {
        var keys = new Dictionary<int, string>
        {
            [(int)VirtualKey.Pause] = "Pause",
            [(int)VirtualKey.Scroll] = "Scroll Lock",
            [(int)VirtualKey.Insert] = "Insert"
        };
        // F12 is reserved for the debugger by Windows.
        for (int i = 0; i < 11; i++) keys.Add((int)VirtualKey.F1 + i, $"F{i + 1}");
        foreach (char key in Letters + "0123456789") keys.Add(key, key.ToString());
        return keys;
    }

    private static Dictionary<int, string> BuildPrecisionKeys()
    {
        var keys = new Dictionary<int, string>
        {
            [(int)VirtualKey.CapsLock] = "CapsLock",
            [(int)VirtualKey.Space] = "空格"
        };
        foreach (char key in Letters + "0123456789") keys.Add(key, key.ToString());
        for (int i = 0; i < 12; i++) keys.Add((int)VirtualKey.F1 + i, $"F{i + 1}");
        return keys;
    }

    public int Modifier { get; init; }
    public char Activate { get; init; } = 'E';
    public char Identify { get; init; } = 'F';
    public bool ExitOnUnboundKey { get; init; } = true;
    public uint PauseModifier { get; init; }
    public int PauseKey { get; init; } = (int)VirtualKey.Pause;
    internal string PauseChord => PauseModifier == 0 ? PauseKeys[PauseKey]
        : $"{PauseModifiers[PauseModifier]} + {PauseKeys[PauseKey]}";
    public string Keys { get; init; } = "IJKLUOPBXVGTRFCQSYH";
    public int CharacterKey { get; init; } = (int)VirtualKey.Space;
    internal string CharacterLabel => CharacterKeys[CharacterKey];
    // These commands are active only before the first label letter in control hints.
    internal string HintInitials => HintKeys.Replace(this[Command.SelectText].ToString(), "")
        .Replace(((char)CharacterKey).ToString(), "");
    public int PrecisionKey { get; init; } = (int)VirtualKey.CapsLock;
    internal string PrecisionLabel => PrecisionKeys[PrecisionKey];
    public int InitialSpeed { get; init; } = 350;
    public int MaxSpeed { get; init; } = 770;
    public int Acceleration { get; init; } = 1050;
    public int ScrollSpeed { get; init; } = 12;
    public int Columns { get; init; } = 16;
    public int Rows { get; init; } = 9;
    public int FontSize { get; init; } = 16;
    public string LabelFont { get; init; } = "Consolas";
    public const int Gold = 0xFFDF6B, Ink = 0x122233, White = 0xFFFFFF, Mint = 0x2FDFCA;
    public int LabelBackground { get; init; } = Gold;
    public int LabelForeground { get; init; } = Ink;
    public int LabelBorder { get; init; } = Ink;
    public bool HideLabelBorder { get; init; }
    public const int Cyan = 0x0FA2C0;
    public int TargetBorder { get; init; } = Cyan;
    public bool HideTargetBorder { get; init; }
    internal double BorderWidth => HideLabelBorder ? 0 : DarkLabels ? 2 : 1.5;
    public int BackgroundTransparency { get; init; }
    public bool AutoClick { get; init; }
    public bool WholeScreen { get; init; }
    public HintSource DefaultHints { get; init; } = HintSource.Vision;
    public bool Indicator { get; init; } = true;
    public bool MinimizeToTray { get; init; } = true;
    public bool DarkLabels { get; init; }

    public char this[Command command] => Keys[(int)command];
    public string Chord(char key) => $"{Modifiers[Modifier]} + {key}";

    public void Validate()
    {
        if (!Enum.IsDefined(DefaultHints))
            throw new InvalidDataException("请选择有效的提示识别方式。");
        if (Modifier < 0 || Modifier >= Modifiers.Length || !Letters.Contains(Activate) ||
            !Letters.Contains(Identify) || Activate == Identify)
            throw new InvalidDataException("两个全局快捷键需要使用不同的字母。");
        if (!PauseModifiers.ContainsKey(PauseModifier) || !PauseKeys.ContainsKey(PauseKey))
            throw new InvalidDataException("请选择有效的暂停 / 恢复快捷键。");
        if (PauseModifier == 0 && PauseKey is >= '0' and <= '9' or >= 'A' and <= 'Z')
            throw new InvalidDataException("用字母或数字暂停时，请添加修饰键，以免影响正常输入。");
        if (PauseKey == (int)VirtualKey.Pause && (PauseModifier & 2) != 0)
            throw new InvalidDataException("Ctrl + Pause 会触发 Break，请更换暂停键或去掉 Ctrl。");
        if (PauseModifier == ModifierCodes[Modifier] && (PauseKey == Activate || PauseKey == Identify))
            throw new InvalidDataException("暂停 / 恢复不能与鼠标控制或控件提示使用相同的快捷键。");
        if (PauseModifier == 0 && (PauseKey == PrecisionKey || PauseKey == CharacterKey))
            throw new InvalidDataException("暂停 / 恢复单键不能与精细移动或逐字选取重复。");
        if (Keys is null || Keys.Length != Names.Length || !Keys.All(Letters.Contains))
            throw new InvalidDataException("请为每个动作选择一个字母键。");
        for (int i = 0; i < Keys.Length; i++)
        {
            int first = Keys.IndexOf(Keys[i]);
            if (first != i)
                throw new InvalidDataException($"按键 {Keys[i]} 同时分配给了「{Names[first]}」和「{Names[i]}」。");
        }
        if (!PrecisionKeys.ContainsKey(PrecisionKey))
            throw new InvalidDataException("请选择有效的精细移动键。");
        if (!CharacterKeys.ContainsKey(CharacterKey) || CharacterKey == this[Command.SelectText])
            throw new InvalidDataException("请选择与快速选字不同的逐字选取键。");
        int conflict = Keys.IndexOf((char)PrecisionKey);
        if (conflict >= 0)
            throw new InvalidDataException($"按键 {PrecisionLabel} 同时分配给了「{Names[conflict]}」和「精细移动」。");
        if (InitialSpeed > MaxSpeed)
            throw new InvalidDataException("起步速度不能超过最高速度。");
        if (string.IsNullOrWhiteSpace(LabelFont) || LabelFont.Length > 256 ||
            LabelBackground is < 0 or > White || LabelForeground is < 0 or > White ||
            LabelBorder is < 0 or > White || TargetBorder is < 0 or > White ||
            BackgroundTransparency is < 0 or > 100)
            throw new InvalidDataException("请检查标签字体、颜色和背景透明度。");
        if (InitialSpeed is < 50 or > 1000 || MaxSpeed is < 100 or > 4000 ||
            Acceleration is < 100 or > 6000 || ScrollSpeed is < 1 or > 40 ||
            Columns is < 4 or > 26 || Rows is < 3 or > 24 || FontSize is < 11 or > 26)
            throw new InvalidDataException("速度、网格或字号超出了可用范围。");
    }

    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MouseMaster.Desktop");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "settings.json");

    public static Preferences Load()
    {
        if (!File.Exists(FilePath)) return new();
        var settings = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath))
            ?? throw new InvalidDataException("设置为空。");
        if (settings.Keys?.Length == (int)Command.SelectText)
        {
            // v1.0.0 had 16 actions. Preserve custom keys, including an already assigned S.
            char select = ("S" + Letters).First(c => !settings.Keys.Contains(c) && settings.PrecisionKey != c);
            settings = settings with
            {
                Keys = settings.Keys + select,
                LabelBackground = settings.DarkLabels ? Ink : Gold,
                LabelForeground = settings.DarkLabels ? White : Ink
            };
        }
        if (settings.Keys?.Length == (int)Command.Forward)
        {
            // The original S binding becomes the two-label action. Keep all other custom assignments.
            string keys = settings.Keys;
            foreach (char preferred in "YH")
                keys += (preferred + Letters).First(c => !keys.Contains(c) && settings.PrecisionKey != c);
            settings = settings with { Keys = keys, LabelBorder = settings.DarkLabels ? Mint : Ink };
        }
        settings.Validate();
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(DirectoryPath);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temporary, FilePath, true);
    }
}
