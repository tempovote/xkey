using System;
using System.Windows;
using System.Windows.Input;
using XKey.Models;
using XKey.Native;

namespace XKey.Views;

public partial class HotkeyRecorderWindow : Window
{
    private readonly bool _allowModifierOnly;
    private readonly int _preserveBeepBit;
    private int _maxModMask;
    private bool _nonModifierPressed;

    public int RecordedHotkey { get; private set; }

    public HotkeyRecorderWindow(int currentHotkey, bool allowModifierOnly)
    {
        InitializeComponent();
        _allowModifierOnly = allowModifierOnly;
        _preserveBeepBit = currentHotkey & 0x8000;
        RecordedHotkey = currentHotkey;
        PreviewText.Text = AppSettings.FormatHotkey(currentHotkey);

        Loaded += (_, _) => EngineBridge.XKeySetSuspended(1);
        Closed += (_, _) => EngineBridge.XKeySetSuspended(0);
    }

    private int GetModifierMask()
    {
        int mods = 0;
        var m = Keyboard.Modifiers;
        if ((m & ModifierKeys.Control) != 0) mods |= 0x100;
        if ((m & ModifierKeys.Alt) != 0) mods |= 0x200;
        if ((m & ModifierKeys.Windows) != 0) mods |= 0x400;
        if ((m & ModifierKeys.Shift) != 0) mods |= 0x800;
        return mods;
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.System;

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        Key key = (e.Key == Key.System) ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            DialogResult = false;
            Close();
            return;
        }

        int mods = GetModifierMask();
        if (IsModifierKey(key))
        {
            if (mods > _maxModMask) _maxModMask = mods;
            PreviewText.Text = AppSettings.FormatHotkey(_preserveBeepBit | mods | unchecked((int)0xFE0000FE));
            return;
        }

        _nonModifierPressed = true;
        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0 || vk >= 0xFE) return;

        if (!_allowModifierOnly && mods == 0)
        {
            PreviewText.Text = "Cần ít nhất 1 phím bổ trợ (Ctrl / Alt / Shift)";
            return;
        }

        byte displayChar = vk switch
        {
            >= 0x41 and <= 0x5A => (byte)(vk + 32), // lowercase ASCII for display
            >= 0x30 and <= 0x39 => (byte)vk,
            0x20 => 32,
            _ => 0xFE
        };

        RecordedHotkey = _preserveBeepBit | mods | (vk & 0xFF) | (displayChar << 24);
        DialogResult = true;
        Close();
    }

    private void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_allowModifierOnly || _nonModifierPressed || _maxModMask == 0) return;
        int remaining = GetModifierMask();
        if (remaining == 0)
        {
            RecordedHotkey = _preserveBeepBit | _maxModMask | unchecked((int)0xFE0000FE);
            DialogResult = true;
            Close();
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        RecordedHotkey = _preserveBeepBit | EngineBridge.EmptyHotkey;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
