using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using XKey.Native;

namespace XKey.Models;

public sealed class AppSettings
{
    public static readonly string[] InputTypeNames =
    {
        "Telex",
        "VNI",
        "Simple Telex 1",
        "Simple Telex 2"
    };

    public static readonly string[] CodeTableNames =
    {
        "Unicode dựng sẵn",
        "TCVN3 (ABC)",
        "VNI Windows",
        "Unicode tổ hợp",
        "Vietnamese Locale CP 1258"
    };

    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XKey");

    public static string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public static string MacroDataPath => Path.Combine(DataDirectory, "macros.dat");
    public static string SmartSwitchDataPath => Path.Combine(DataDirectory, "smartswitch.dat");

    // Core typing state
    public bool IsVietnamese { get; set; } = true;
    public int InputType { get; set; } = 0;
    public int CodeTable { get; set; } = 0;
    public int SwitchKeyStatus { get; set; } = EngineBridge.DefaultSwitchStatus;

    // Spelling & typing options
    public bool CheckSpelling { get; set; } = true;
    public bool ModernOrthography { get; set; } = false;
    public bool FreeMark { get; set; } = false;
    public bool QuickTelex { get; set; } = false;
    public bool RestoreIfWrongSpelling { get; set; } = false;
    public bool FixRecommendBrowser { get; set; } = true;
    public bool UpperCaseFirstChar { get; set; } = false;
    public bool TempOffSpelling { get; set; } = false;
    public bool AllowZFWJ { get; set; } = false;
    public bool QuickStartConsonant { get; set; } = false;
    public bool QuickEndConsonant { get; set; } = false;
    public bool TempOffByAlt { get; set; } = false;
    public bool OtherLanguage { get; set; } = true;

    // Macro
    public bool UseMacro { get; set; } = true;
    public bool UseMacroInEnglishMode { get; set; } = false;
    public bool AutoCapsMacro { get; set; } = false;

    // Convert tool
    public int ConvertFromCode { get; set; } = 0;
    public int ConvertToCode { get; set; } = 0;
    public int ConvertCaseMode { get; set; } = 0; // 0 none, 1 ALL CAPS, 2 all lower, 3 Cap first, 4 Cap Each Word
    public bool ConvertRemoveMark { get; set; } = false;
    public bool ConvertAlert { get; set; } = true;
    public int ConvertHotKey { get; set; } = EngineBridge.EmptyHotkey;

    // Clipboard
    public bool ClipboardEnabled { get; set; } = true;
    // Default Ctrl+Shift+V (VK_V = 0x56, Ctrl=0x100 | Shift=0x800, char 'v'=0x76)
    public int ClipboardHotKey { get; set; } = 0x76000956;
    public int ClipboardMaxItems { get; set; } = 30;
    public bool ClipboardPinOnTop { get; set; } = true;
    public bool ClipboardAutoHide { get; set; } = true;

    // System
    public bool UseSmartSwitchKey { get; set; } = true;
    public bool RememberCode { get; set; } = true;
    public bool SendKeyStepByStep { get; set; } = false;
    public bool GrayIcon { get; set; } = false;
    public bool ShowUIOnStartup { get; set; } = false;
    public bool AutoCheckUpdate { get; set; } = true;
    public bool AutoInstallUpdate { get; set; } = false;
    public DateTime? LastUpdateCheckUtc { get; set; }
    public string? SkippedUpdateVersion { get; set; }

    public XKeyEngineConfig ToEngineConfig() => new()
    {
        Language = IsVietnamese ? 1 : 0,
        InputType = InputType,
        CodeTable = CodeTable,
        SwitchKeyStatus = SwitchKeyStatus,
        CheckSpelling = CheckSpelling ? 1 : 0,
        UseModernOrthography = ModernOrthography ? 1 : 0,
        FreeMark = FreeMark ? 1 : 0,
        QuickTelex = QuickTelex ? 1 : 0,
        RestoreIfWrongSpelling = RestoreIfWrongSpelling ? 1 : 0,
        FixRecommendBrowser = FixRecommendBrowser ? 1 : 0,
        UpperCaseFirstChar = UpperCaseFirstChar ? 1 : 0,
        TempOffSpelling = TempOffSpelling ? 1 : 0,
        AllowConsonantZFWJ = AllowZFWJ ? 1 : 0,
        QuickStartConsonant = QuickStartConsonant ? 1 : 0,
        QuickEndConsonant = QuickEndConsonant ? 1 : 0,
        TempOffEngineByAlt = TempOffByAlt ? 1 : 0,
        OtherLanguage = OtherLanguage ? 1 : 0,
        UseMacro = UseMacro ? 1 : 0,
        UseMacroInEnglishMode = UseMacroInEnglishMode ? 1 : 0,
        AutoCapsMacro = AutoCapsMacro ? 1 : 0,
        UseSmartSwitchKey = UseSmartSwitchKey ? 1 : 0,
        RememberCode = RememberCode ? 1 : 0,
        SendKeyStepByStep = SendKeyStepByStep ? 1 : 0
    };

    public XKeyConvertConfig ToConvertConfig() => new()
    {
        FromCode = ConvertFromCode,
        ToCode = ConvertToCode,
        ToAllCaps = ConvertCaseMode == 1 ? 1 : 0,
        ToAllNonCaps = ConvertCaseMode == 2 ? 1 : 0,
        ToCapsFirstLetter = ConvertCaseMode == 3 ? 1 : 0,
        ToCapsEachWord = ConvertCaseMode == 4 ? 1 : 0,
        RemoveMark = ConvertRemoveMark ? 1 : 0,
        HotKey = ConvertHotKey
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null) return loaded;
            }
        }
        catch
        {
            // Fall back to defaults on corrupted file.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore disk write errors silently.
        }
    }

    public static bool IsRunOnStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false);
            return key?.GetValue("XKey") is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetRunOnStartup(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return;
            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue("XKey", $"\"{exePath}\"");
                }
            }
            else
            {
                key.DeleteValue("XKey", false);
            }
        }
        catch
        {
            // Ignore registry errors.
        }
    }

    /// <summary>
    /// If Run-on-Startup is enabled, keep the registry target synchronized with the
    /// currently running XKey.exe path so moving/re-extracting the app never leaves
    /// Windows launching a stale or broken copy on reboot.
    /// </summary>
    public static void SyncRunOnStartupPathIfEnabled()
    {
        try
        {
            string? exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath)) return;

            using var readKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false);
            if (readKey?.GetValue("XKey") is not string currentVal || string.IsNullOrWhiteSpace(currentVal))
            {
                return;
            }

            string existingPath = currentVal.Trim().Trim('"');
            if (string.Equals(existingPath, exePath, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // Avoid replacing a valid permanent install path if launched transiently from %TEMP% (e.g. Explorer zip preview).
            string tempDir = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            string fullExePath = Path.GetFullPath(exePath);
            if (fullExePath.StartsWith(tempDir, StringComparison.OrdinalIgnoreCase) && File.Exists(existingPath))
            {
                return;
            }

            using var writeKey = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
            writeKey?.SetValue("XKey", $"\"{exePath}\"");
        }
        catch
        {
            // Ignore registry errors.
        }
    }

    public static string FormatHotkey(int status)
    {
        uint val = unchecked((uint)status);
        if ((val & ~0x8000u) == 0xFE0000FEu) return "Chưa đặt";

        var parts = new List<string>();
        if ((val & 0x100u) != 0) parts.Add("Ctrl");
        if ((val & 0x200u) != 0) parts.Add("Alt");
        if ((val & 0x400u) != 0) parts.Add("Win");
        if ((val & 0x800u) != 0) parts.Add("Shift");

        byte vk = (byte)(val & 0xFFu);
        byte ch = (byte)((val >> 24) & 0xFFu);
        if (vk != 0xFE)
        {
            if (vk == 0x20 || ch == 32) parts.Add("Space");
            else if (ch >= 33 && ch <= 126) parts.Add(((char)ch).ToString().ToUpperInvariant());
            else parts.Add(VkToLabel(vk));
        }

        return parts.Count == 0 ? "Chưa đặt" : string.Join(" + ", parts);
    }

    private static string VkToLabel(byte vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        0x20 => "Space",
        0xC0 => "`",
        0xBD => "-",
        0xBB => "=",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBA => ";",
        0xDE => "'",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        _ => $"VK_{vk:X2}"
    };
}
