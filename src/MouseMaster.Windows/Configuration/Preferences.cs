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
    Scroll, Fast, Grid, Hints, Recursive, Controls, Screen, Quit, SelectText
}

internal sealed record Preferences
{
    public static readonly string[] Names = [
        "向上", "向左", "向下", "向右", "左键", "右键", "中键", "锁定 / 释放左键",
        "滚动修饰键", "加速", "四宫格", "字母网格", "九宫格", "控件提示", "切换屏幕", "退出控制", "快速选字"
    ];
    // Append choices to preserve the modifier indices stored by earlier versions.
    public static readonly string[] Modifiers = ["Alt", "Ctrl + Alt", "Ctrl + Shift", "Alt + Shift",
        "Win", "Win + Ctrl", "Win + Alt", "Win + Shift", "Win + Ctrl + Shift", "Win + Ctrl + Alt", "Win + Alt + Shift"];
    public static readonly uint[] ModifierCodes = [1, 3, 6, 5, 8, 10, 9, 12, 14, 11, 13];
    public static readonly string[] HintSources = ["视觉识别", "精简视觉", "Windows UIA", "字母网格"];
    public const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
    public const string HintKeys = "QWERTASDFGZXCVBYUIOPHJKLNM";
    public static readonly IReadOnlyDictionary<int, string> PrecisionKeys = BuildPrecisionKeys();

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
    public string Keys { get; init; } = "IJKLUOPBXVGTRFCQS";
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
    public const int Gold = 0xFFDF6B, Ink = 0x122233, White = 0xFFFFFF;
    public int LabelBackground { get; init; } = Gold;
    public int LabelForeground { get; init; } = Ink;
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
        int conflict = Keys.IndexOf((char)PrecisionKey);
        if (conflict >= 0)
            throw new InvalidDataException($"按键 {PrecisionLabel} 同时分配给了「{Names[conflict]}」和「精细移动」。");
        if (InitialSpeed > MaxSpeed)
            throw new InvalidDataException("起步速度不能超过最高速度。");
        if (string.IsNullOrWhiteSpace(LabelFont) || LabelFont.Length > 256 ||
            LabelBackground is < 0 or > White || LabelForeground is < 0 or > White ||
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
