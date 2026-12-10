using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using XKey.Models;

namespace XKey.Services;

public sealed class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _updateBannerItem;
    private readonly ToolStripSeparator _updateBannerSep;
    private readonly ToolStripMenuItem _vietnameseItem;
    private readonly ToolStripMenuItem[] _inputTypeItems;
    private readonly ToolStripMenuItem[] _codeTableItems;
    private readonly ToolStripMenuItem _clipboardItem;

    private Icon? _currentIcon;
    private IntPtr _currentHIcon;

    public event Action? ToggleLanguageRequested;
    public event Action<int>? InputTypeSelected;
    public event Action<int>? CodeTableSelected;
    public event Action? QuickConvertRequested;
    public event Action? ClipboardPickerRequested;
    public event Action<string>? OpenSettingsRequested;
    public event Action? CheckUpdateRequested;
    public event Action? ExitRequested;

    public TrayIconService()
    {
        _menu = new ContextMenuStrip();

        _updateBannerItem = new ToolStripMenuItem("Có bản cập nhật mới…")
        {
            Visible = false,
            Font = new Font(_menu.Font, FontStyle.Bold)
        };
        _updateBannerItem.Click += (_, _) => OpenSettingsRequested?.Invoke("system");
        _updateBannerSep = new ToolStripSeparator { Visible = false };
        _menu.Items.Add(_updateBannerItem);
        _menu.Items.Add(_updateBannerSep);

        _vietnameseItem = new ToolStripMenuItem("Tiếng Việt") { CheckOnClick = false };
        _vietnameseItem.Click += (_, _) => ToggleLanguageRequested?.Invoke();
        _menu.Items.Add(_vietnameseItem);

        _menu.Items.Add(new ToolStripSeparator());

        var inputTypeMenu = new ToolStripMenuItem("Kiểu gõ");
        _inputTypeItems = new ToolStripMenuItem[AppSettings.InputTypeNames.Length];
        for (int i = 0; i < AppSettings.InputTypeNames.Length; i++)
        {
            int idx = i;
            var item = new ToolStripMenuItem(AppSettings.InputTypeNames[i]);
            item.Click += (_, _) => InputTypeSelected?.Invoke(idx);
            _inputTypeItems[i] = item;
            inputTypeMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(inputTypeMenu);

        var codeTableMenu = new ToolStripMenuItem("Bảng mã");
        _codeTableItems = new ToolStripMenuItem[AppSettings.CodeTableNames.Length];
        for (int i = 0; i < AppSettings.CodeTableNames.Length; i++)
        {
            int idx = i;
            var item = new ToolStripMenuItem(AppSettings.CodeTableNames[i]);
            item.Click += (_, _) => CodeTableSelected?.Invoke(idx);
            _codeTableItems[i] = item;
            codeTableMenu.DropDownItems.Add(item);
        }
        _menu.Items.Add(codeTableMenu);

        _menu.Items.Add(new ToolStripSeparator());

        var quickConvertItem = new ToolStripMenuItem("Chuyển mã nhanh");
        quickConvertItem.Click += (_, _) => QuickConvertRequested?.Invoke();
        _menu.Items.Add(quickConvertItem);

        var macroItem = new ToolStripMenuItem("Gõ tắt…");
        macroItem.Click += (_, _) => OpenSettingsRequested?.Invoke("macro");
        _menu.Items.Add(macroItem);

        _clipboardItem = new ToolStripMenuItem("Lịch sử Clipboard");
        _clipboardItem.Click += (_, _) => ClipboardPickerRequested?.Invoke();
        _menu.Items.Add(_clipboardItem);

        _menu.Items.Add(new ToolStripSeparator());

        var settingsItem = new ToolStripMenuItem("Bảng điều khiển…");
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke("typing");
        _menu.Items.Add(settingsItem);

        var checkUpdateItem = new ToolStripMenuItem("Kiểm tra cập nhật…");
        checkUpdateItem.Click += (_, _) => CheckUpdateRequested?.Invoke();
        _menu.Items.Add(checkUpdateItem);

        var aboutItem = new ToolStripMenuItem("Giới thiệu XKey");
        aboutItem.Click += (_, _) => OpenSettingsRequested?.Invoke("about");
        _menu.Items.Add(aboutItem);

        _menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Thoát XKey");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _menu,
            Visible = true,
            Text = "XKey — Tiếng Việt"
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ToggleLanguageRequested?.Invoke();
            }
        };
        _notifyIcon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenSettingsRequested?.Invoke("typing");
            }
        };
    }

    public void Refresh(AppSettings settings)
    {
        _vietnameseItem.Checked = settings.IsVietnamese;
        string switchHint = AppSettings.FormatHotkey(settings.SwitchKeyStatus);
        _vietnameseItem.Text = switchHint != "Chưa đặt" ? $"Tiếng Việt ({switchHint})" : "Tiếng Việt";

        for (int i = 0; i < _inputTypeItems.Length; i++)
        {
            _inputTypeItems[i].Checked = settings.InputType == i;
        }
        for (int i = 0; i < _codeTableItems.Length; i++)
        {
            _codeTableItems[i].Checked = settings.CodeTable == i;
        }

        _clipboardItem.Visible = settings.ClipboardEnabled;
        string clipHint = AppSettings.FormatHotkey(settings.ClipboardHotKey);
        _clipboardItem.Text = clipHint != "Chưa đặt" ? $"Lịch sử Clipboard ({clipHint})" : "Lịch sử Clipboard";

        _notifyIcon.Text = settings.IsVietnamese ? "XKey — Tiếng Việt" : "XKey — English";
        UpdateIcon(settings.IsVietnamese, settings.GrayIcon);
    }

    public void SetUpdateAvailable(string? version)
    {
        bool visible = !string.IsNullOrWhiteSpace(version);
        _updateBannerItem.Visible = visible;
        _updateBannerSep.Visible = visible;
        if (visible)
        {
            _updateBannerItem.Text = $"Cập nhật XKey {version}…";
        }
    }

    public void ShowBalloon(string title, string message)
    {
        _notifyIcon.BalloonTipTitle = title;
        _notifyIcon.BalloonTipText = message;
        _notifyIcon.ShowBalloonTip(3500);
    }

    private void UpdateIcon(bool vietnamese, bool gray)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            Color bgColor = gray
                ? (vietnamese ? Color.FromArgb(45, 45, 48) : Color.FromArgb(110, 110, 115))
                : (vietnamese ? Color.FromArgb(0x00, 0x66, 0xAB) : Color.FromArgb(95, 105, 115));

            using var path = CreateRoundedRect(new RectangleF(2, 2, 28, 28), 6);
            using var bgBrush = new SolidBrush(bgColor);
            g.FillPath(bgBrush, path);

            string glyph = vietnamese ? "V" : "E";
            using var font = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fgBrush = new SolidBrush(Color.White);
            var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center
            };
            g.DrawString(glyph, font, fgBrush, new RectangleF(2, 3, 28, 28), sf);
        }

        IntPtr newHIcon = bmp.GetHicon();
        var newIcon = Icon.FromHandle(newHIcon);
        _notifyIcon.Icon = newIcon;

        _currentIcon?.Dispose();
        if (_currentHIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentHIcon);
        }
        _currentIcon = newIcon;
        _currentHIcon = newHIcon;
    }

    private static GraphicsPath CreateRoundedRect(RectangleF bounds, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _currentIcon?.Dispose();
        if (_currentHIcon != IntPtr.Zero)
        {
            DestroyIcon(_currentHIcon);
            _currentHIcon = IntPtr.Zero;
        }
    }
}
