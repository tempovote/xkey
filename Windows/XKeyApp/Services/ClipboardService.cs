using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using XKey.Models;

namespace XKey.Services;

public sealed class ClipItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool IsImage { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? HtmlText { get; set; }
    public string? ImageFile { get; set; }
    public List<string>? FilePaths { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string? SourceApp { get; set; }
    public bool Pinned { get; set; }

    public string Subtitle
    {
        get
        {
            string app = string.IsNullOrWhiteSpace(SourceApp) ? "Khác" : SourceApp;
            var delta = DateTime.Now - Timestamp;
            string rel = delta.TotalSeconds < 60
                ? "vừa xong"
                : delta.TotalMinutes < 60
                    ? $"{(int)delta.TotalMinutes} phút trước"
                    : delta.TotalHours < 24
                        ? $"{(int)delta.TotalHours} giờ trước"
                        : $"{(int)delta.TotalDays} ngày trước";
            return $"{app} • {rel}";
        }
    }

    public string DisplayText =>
        IsImage ? Text : Regex.Replace(Text.Trim(), @"\s+", " ");
}

public sealed class ClipboardService : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_ID = 0x4D4B;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private sealed class MessageWindow : NativeWindow
    {
        private readonly Action _onClipboardUpdate;
        private readonly Action _onHotKey;

        public MessageWindow(Action onClipboardUpdate, Action onHotKey)
        {
            _onClipboardUpdate = onClipboardUpdate;
            _onHotKey = onHotKey;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_CLIPBOARDUPDATE)
            {
                _onClipboardUpdate();
            }
            else if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
            {
                _onHotKey();
            }
            base.WndProc(ref m);
        }
    }

    private readonly AppSettings _settings;
    private readonly MessageWindow _window;
    private readonly string _itemsPath;
    private readonly string _imagesDir;
    private readonly List<ClipItem> _items = new();
    private bool _listening;
    private bool _hotKeyRegistered;
    private bool _ignoreNextUpdate;

    public event Action? ItemsChanged;
    public event Action<IntPtr>? HotKeyPressed;

    public IReadOnlyList<ClipItem> Items => _items;

    public ClipboardService(AppSettings settings)
    {
        _settings = settings;
        _itemsPath = Path.Combine(AppSettings.DataDirectory, "clipboard.json");
        _imagesDir = Path.Combine(AppSettings.DataDirectory, "clipboard");
        Directory.CreateDirectory(_imagesDir);

        _window = new MessageWindow(OnClipboardChanged, OnGlobalHotKey);
        LoadItems();
        ApplySettings();
    }

    public string? GetImagePath(ClipItem item) =>
        string.IsNullOrEmpty(item.ImageFile) ? null : Path.Combine(_imagesDir, item.ImageFile);

    public void ApplySettings()
    {
        if (_settings.ClipboardEnabled)
        {
            if (!_listening)
            {
                _listening = AddClipboardFormatListener(_window.Handle);
            }
            RegisterConfiguredHotKey();
            Trim();
        }
        else
        {
            if (_listening)
            {
                RemoveClipboardFormatListener(_window.Handle);
                _listening = false;
            }
            UnregisterConfiguredHotKey();
        }
    }

    public void SuspendHotKey() => UnregisterConfiguredHotKey();
    public void ResumeHotKey()
    {
        if (_settings.ClipboardEnabled) RegisterConfiguredHotKey();
    }

    private void RegisterConfiguredHotKey()
    {
        UnregisterConfiguredHotKey();
        uint val = unchecked((uint)_settings.ClipboardHotKey);
        byte vk = (byte)(val & 0xFFu);
        if (vk == 0xFE || vk == 0) return;

        uint mods = MOD_NOREPEAT;
        if ((val & 0x100u) != 0) mods |= MOD_CONTROL;
        if ((val & 0x200u) != 0) mods |= MOD_ALT;
        if ((val & 0x400u) != 0) mods |= MOD_WIN;
        if ((val & 0x800u) != 0) mods |= MOD_SHIFT;
        if (mods == MOD_NOREPEAT) return;

        _hotKeyRegistered = RegisterHotKey(_window.Handle, HOTKEY_ID, mods, vk);
    }

    private void UnregisterConfiguredHotKey()
    {
        if (_hotKeyRegistered)
        {
            UnregisterHotKey(_window.Handle, HOTKEY_ID);
            _hotKeyRegistered = false;
        }
    }

    private void OnGlobalHotKey()
    {
        IntPtr prevWindow = GetForegroundWindow();
        HotKeyPressed?.Invoke(prevWindow);
    }

    private void OnClipboardChanged()
    {
        if (!_settings.ClipboardEnabled) return;
        if (_ignoreNextUpdate)
        {
            _ignoreNextUpdate = false;
            return;
        }

        try
        {
            var dataObj = Clipboard.GetDataObject();
            if (dataObj == null || IsSensitive(dataObj)) return;

            string? sourceApp = GetForegroundAppName();

            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                if (files != null && files.Count > 0)
                {
                    var paths = files.Cast<string>().ToList();
                    AddFiles(paths, sourceApp);
                    return;
                }
            }

            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText();
                if (!string.IsNullOrEmpty(text))
                {
                    string? html = Clipboard.ContainsText(TextDataFormat.Html)
                        ? Clipboard.GetText(TextDataFormat.Html)
                        : null;
                    AddText(text, html, sourceApp);
                    return;
                }
            }

            if (Clipboard.ContainsImage())
            {
                using var img = Clipboard.GetImage();
                if (img != null)
                {
                    AddImage(img, sourceApp);
                }
            }
        }
        catch
        {
            // Clipboard may be locked momentarily by another process.
        }
    }

    private static bool IsSensitive(IDataObject dataObj)
    {
        // Standard Windows password manager exclusion formats
        string[] blockedFormats =
        {
            "ExcludeClipboardContentFromMonitorProcessing",
            "CanIncludeInClipboardHistory",
            "org.nspasteboard.ConcealedType"
        };
        foreach (string fmt in blockedFormats)
        {
            if (dataObj.GetDataPresent(fmt))
            {
                if (fmt == "CanIncludeInClipboardHistory")
                {
                    if (dataObj.GetData(fmt) is MemoryStream ms && ms.Length >= 4)
                    {
                        var bytes = ms.ToArray();
                        if (BitConverter.ToInt32(bytes, 0) == 0) return true;
                    }
                }
                else
                {
                    return true;
                }
            }
        }
        return false;
    }

    private int FirstUnpinnedIndex()
    {
        int idx = _items.FindIndex(i => !i.Pinned);
        return idx < 0 ? _items.Count : idx;
    }

    private void AddText(string text, string? html, string? source)
    {
        if (_items.Any(i => i.Pinned && !i.IsImage && i.Text == text)) return;
        _items.RemoveAll(i => !i.Pinned && !i.IsImage && i.FilePaths == null && i.Text == text);
        _items.Insert(FirstUnpinnedIndex(), new ClipItem
        {
            IsImage = false,
            Text = text,
            HtmlText = html,
            SourceApp = source,
            Timestamp = DateTime.Now
        });
        TrimAndSave();
    }

    private void AddImage(Image img, string? source)
    {
        string filename = $"{Guid.NewGuid()}.png";
        string path = Path.Combine(_imagesDir, filename);
        img.Save(path, ImageFormat.Png);

        _items.Insert(FirstUnpinnedIndex(), new ClipItem
        {
            IsImage = true,
            Text = $"Hình ảnh {img.Width}×{img.Height}",
            ImageFile = filename,
            SourceApp = source,
            Timestamp = DateTime.Now
        });
        TrimAndSave();
    }

    private void AddFiles(List<string> paths, string? source)
    {
        string label = paths.Count switch
        {
            1 => $"Tệp: {Path.GetFileName(paths[0])}",
            2 => $"{Path.GetFileName(paths[0])}, {Path.GetFileName(paths[1])}",
            _ => $"{Path.GetFileName(paths[0])}, {Path.GetFileName(paths[1])} và {paths.Count - 2} tệp khác"
        };

        if (_items.Any(i => i.Pinned && i.FilePaths?.FirstOrDefault() == paths[0])) return;
        _items.RemoveAll(i => !i.Pinned && i.FilePaths?.FirstOrDefault() == paths[0]);

        _items.Insert(FirstUnpinnedIndex(), new ClipItem
        {
            IsImage = false,
            Text = label,
            FilePaths = paths,
            SourceApp = source,
            Timestamp = DateTime.Now
        });
        TrimAndSave();
    }

    public void TogglePin(ClipItem item)
    {
        int idx = _items.FindIndex(i => i.Id == item.Id);
        if (idx < 0) return;
        var moved = _items[idx];
        _items.RemoveAt(idx);
        moved.Pinned = !moved.Pinned;
        _items.Insert(FirstUnpinnedIndex(), moved);
        SaveItems();
        ItemsChanged?.Invoke();
    }

    public void Remove(ClipItem item)
    {
        DeleteImageFile(item);
        _items.RemoveAll(i => i.Id == item.Id);
        SaveItems();
        ItemsChanged?.Invoke();
    }

    public void ClearUnpinned()
    {
        foreach (var item in _items.Where(i => !i.Pinned))
        {
            DeleteImageFile(item);
        }
        _items.RemoveAll(i => !i.Pinned);
        SaveItems();
        ItemsChanged?.Invoke();
    }

    public void StripFormatting(ClipItem item)
    {
        int idx = _items.FindIndex(i => i.Id == item.Id);
        if (idx < 0) return;
        string clean = CleanMarkdown(item.Text);
        item.Text = clean;
        item.HtmlText = null;
        SaveItems();
        ItemsChanged?.Invoke();
    }

    public async void PasteItem(ClipItem item, IntPtr targetWindow)
    {
        try
        {
            _ignoreNextUpdate = true;

            if (item.FilePaths != null && item.FilePaths.Count > 0)
            {
                var existing = item.FilePaths.Where(p => File.Exists(p) || Directory.Exists(p)).ToList();
                if (existing.Count > 0)
                {
                    var col = new StringCollection();
                    col.AddRange(existing.ToArray());
                    Clipboard.SetFileDropList(col);
                }
            }
            else if (item.IsImage)
            {
                string? imgPath = GetImagePath(item);
                if (imgPath != null && File.Exists(imgPath))
                {
                    using var img = Image.FromFile(imgPath);
                    Clipboard.SetImage(img);
                }
            }
            else
            {
                var dataObj = new DataObject();
                dataObj.SetData(DataFormats.UnicodeText, true, item.Text);
                if (!string.IsNullOrEmpty(item.HtmlText))
                {
                    dataObj.SetData(DataFormats.Html, true, item.HtmlText);
                }
                Clipboard.SetDataObject(dataObj, true);
            }

            if (!item.Pinned)
            {
                _items.RemoveAll(i => i.Id == item.Id);
                item.Timestamp = DateTime.Now;
                _items.Insert(FirstUnpinnedIndex(), item);
                SaveItems();
                ItemsChanged?.Invoke();
            }

            if (targetWindow != IntPtr.Zero)
            {
                SetForegroundWindow(targetWindow);
            }

            await Task.Delay(120);
            SendCtrlV();
        }
        catch
        {
            _ignoreNextUpdate = false;
        }
    }

    private static void SendCtrlV()
    {
        const uint INPUT_KEYBOARD = 1;
        const uint KEYEVENTF_KEYUP = 0x0002;
        const ushort VK_CONTROL = 0x11;
        const ushort VK_V = 0x56;

        var inputs = new INPUT[4];
        inputs[0] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_CONTROL } } };
        inputs[1] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_V } } };
        inputs[2] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_V, dwFlags = KEYEVENTF_KEYUP } } };
        inputs[3] = new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_CONTROL, dwFlags = KEYEVENTF_KEYUP } } };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private void Trim()
    {
        int cap = Math.Clamp(_settings.ClipboardMaxItems, 10, 100);
        int pinnedCount = _items.Count(i => i.Pinned);
        int allowedUnpinned = Math.Max(0, cap - pinnedCount);
        var unpinned = _items.Where(i => !i.Pinned).ToList();
        if (unpinned.Count > allowedUnpinned)
        {
            foreach (var dropped in unpinned.Skip(allowedUnpinned))
            {
                DeleteImageFile(dropped);
                _items.RemoveAll(i => i.Id == dropped.Id);
            }
        }
    }

    private void TrimAndSave()
    {
        Trim();
        SaveItems();
        ItemsChanged?.Invoke();
    }

    private void DeleteImageFile(ClipItem item)
    {
        string? p = GetImagePath(item);
        if (p != null && File.Exists(p))
        {
            try { File.Delete(p); } catch { }
        }
    }

    private void LoadItems()
    {
        try
        {
            if (!File.Exists(_itemsPath)) return;
            var loaded = JsonSerializer.Deserialize<List<ClipItem>>(File.ReadAllText(_itemsPath));
            if (loaded == null) return;
            _items.Clear();
            foreach (var item in loaded)
            {
                if (item.IsImage)
                {
                    string? p = GetImagePath(item);
                    if (p == null || !File.Exists(p)) continue;
                }
                _items.Add(item);
            }
        }
        catch
        {
            // Ignore malformed cache.
        }
    }

    private void SaveItems()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDirectory);
            File.WriteAllText(_itemsPath, JsonSerializer.Serialize(_items));
        }
        catch
        {
            // Ignore write errors.
        }
    }

    private static string? GetForegroundAppName()
    {
        try
        {
            IntPtr hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return null;
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    private static string CleanMarkdown(string input)
    {
        string r = Regex.Replace(input, @"\*\*|__", "");
        r = Regex.Replace(r, @"\*|_", "");
        r = Regex.Replace(r, @"(?m)^#{1,6}\s+", "");
        r = r.Replace("`", "");
        r = Regex.Replace(r, @"!\[([^\]]*)\]\([^\)]+\)", "$1");
        r = Regex.Replace(r, @"\[([^\]]+)\]\([^\)]+\)", "$1");
        r = Regex.Replace(r, @"(?m)^[\-*_]{3,}\s*$", "");
        return r;
    }

    public static string NormalizeForSearch(string input)
    {
        string formD = input.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (char c in formD)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c == 'đ' ? 'd' : c == 'Đ' ? 'd' : char.ToLowerInvariant(c));
            }
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_listening)
        {
            RemoveClipboardFormatListener(_window.Handle);
            _listening = false;
        }
        UnregisterConfiguredHotKey();
        _window.DestroyHandle();
    }
}
