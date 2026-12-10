using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace XKey.Native;

[StructLayout(LayoutKind.Sequential)]
public struct XKeyEngineConfig
{
    public int Language;
    public int InputType;
    public int CodeTable;
    public int SwitchKeyStatus;
    public int CheckSpelling;
    public int UseModernOrthography;
    public int FreeMark;
    public int QuickTelex;
    public int RestoreIfWrongSpelling;
    public int FixRecommendBrowser;
    public int UpperCaseFirstChar;
    public int TempOffSpelling;
    public int AllowConsonantZFWJ;
    public int QuickStartConsonant;
    public int QuickEndConsonant;
    public int TempOffEngineByAlt;
    public int OtherLanguage;
    public int UseMacro;
    public int UseMacroInEnglishMode;
    public int AutoCapsMacro;
    public int UseSmartSwitchKey;
    public int RememberCode;
    public int SendKeyStepByStep;
}

[StructLayout(LayoutKind.Sequential)]
public struct XKeyConvertConfig
{
    public int FromCode;
    public int ToCode;
    public int ToAllCaps;
    public int ToAllNonCaps;
    public int ToCapsFirstLetter;
    public int ToCapsEachWord;
    public int RemoveMark;
    public int HotKey;
}

public sealed record MacroEntry(string Text, string Content);

public static class EngineBridge
{
    private const string DllName = "XKeyEngine.dll";

    public const int DefaultSwitchStatus = 0x7A00025A; // Alt+Z
    public const int EmptyHotkey = unchecked((int)0xFE0000FE);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void StateChangedCallback(int language, int codeTable);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void QuickConvertCallback();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate void SmartSwitchDirtyCallback();

    // Keep strong references so GC never collects native callback delegates.
    private static StateChangedCallback? _stateCallback;
    private static QuickConvertCallback? _quickConvertCallback;
    private static SmartSwitchDirtyCallback? _smartSwitchCallback;

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeyInit();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern int XKeyStartHook();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeyStopHook();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern int XKeyIsHookRunning();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern int XKeyEnsureHookHealthy();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeySetSuspended(int suspended);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeyRequestNewSession();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void XKeySetCallbacks(
        StateChangedCallback? onStateChanged,
        QuickConvertCallback? onQuickConvert,
        SmartSwitchDirtyCallback? onSmartSwitchDirty);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeyApplyConfig(ref XKeyEngineConfig config);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeyGetConfig(out XKeyEngineConfig outConfig);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeySetLanguage(int language);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeyToggleLanguage();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeySetInputType(int inputType);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeySetCodeTable(int codeTable);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void XKeyLoadMacroData(byte[] data, int size);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int XKeySaveMacroData(byte[]? outBuf, int capacity);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int XKeyGetMacroCount();

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int XKeyGetMacroAt(int index, byte[] textOut, int textCap, byte[] contentOut, int contentCap);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int XKeyAddMacro([MarshalAs(UnmanagedType.LPUTF8Str)] string text, [MarshalAs(UnmanagedType.LPUTF8Str)] string content);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int XKeyDeleteMacro([MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void XKeyImportMacrosFromFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int append);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void XKeyExportMacrosToFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern void XKeyLoadSmartSwitchData(byte[] data, int size);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int XKeySaveSmartSwitchData(byte[]? outBuf, int capacity);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    public static extern void XKeySetConvertConfig(ref XKeyConvertConfig config);

    [DllImport(DllName, CallingConvention = CallingConvention.StdCall)]
    private static extern int XKeyConvertText([MarshalAs(UnmanagedType.LPUTF8Str)] string input, byte[]? output, int outCapacity);

    public static void RegisterCallbacks(
        StateChangedCallback onStateChanged,
        QuickConvertCallback onQuickConvert,
        SmartSwitchDirtyCallback onSmartSwitchDirty)
    {
        _stateCallback = onStateChanged;
        _quickConvertCallback = onQuickConvert;
        _smartSwitchCallback = onSmartSwitchDirty;
        XKeySetCallbacks(_stateCallback, _quickConvertCallback, _smartSwitchCallback);
    }

    public static void LoadMacroData(byte[] data)
    {
        if (data.Length > 0)
        {
            XKeyLoadMacroData(data, data.Length);
        }
    }

    public static byte[] SaveMacroData()
    {
        int size = XKeySaveMacroData(null, 0);
        if (size <= 0) return Array.Empty<byte>();
        var buf = new byte[size];
        XKeySaveMacroData(buf, size);
        return buf;
    }

    public static List<MacroEntry> GetAllMacros()
    {
        int count = XKeyGetMacroCount();
        var result = new List<MacroEntry>(Math.Max(0, count));
        var textBuf = new byte[1024];
        var contentBuf = new byte[8192];

        for (int i = 0; i < count; i++)
        {
            if (XKeyGetMacroAt(i, textBuf, textBuf.Length, contentBuf, contentBuf.Length) != 0)
            {
                result.Add(new MacroEntry(ReadUtf8CString(textBuf), ReadUtf8CString(contentBuf)));
            }
        }
        return result;
    }

    public static bool AddMacro(string text, string content) => XKeyAddMacro(text, content) != 0;
    public static bool DeleteMacro(string text) => XKeyDeleteMacro(text) != 0;
    public static void ImportMacros(string path, bool append) => XKeyImportMacrosFromFile(path, append ? 1 : 0);
    public static void ExportMacros(string path) => XKeyExportMacrosToFile(path);

    public static void LoadSmartSwitchData(byte[] data)
    {
        if (data.Length > 0)
        {
            XKeyLoadSmartSwitchData(data, data.Length);
        }
    }

    public static byte[] SaveSmartSwitchData()
    {
        int size = XKeySaveSmartSwitchData(null, 0);
        if (size <= 0) return Array.Empty<byte>();
        var buf = new byte[size];
        XKeySaveSmartSwitchData(buf, size);
        return buf;
    }

    public static string ConvertText(string input)
    {
        if (string.IsNullOrEmpty(input)) return input;
        int needed = XKeyConvertText(input, null, 0);
        if (needed <= 1) return input;
        var buf = new byte[needed];
        XKeyConvertText(input, buf, buf.Length);
        return ReadUtf8CString(buf);
    }

    private static string ReadUtf8CString(byte[] buffer)
    {
        int len = Array.IndexOf(buffer, (byte)0);
        if (len < 0) len = buffer.Length;
        return Encoding.UTF8.GetString(buffer, 0, len);
    }
}
