using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using XKey.Models;
using XKey.Native;
using XKey.Services;
using XKey.Views;

namespace XKey;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private AppSettings _settings = new();
    private TrayIconService? _tray;
    private ClipboardService? _clipboard;
    private UpdateService? _updater;
    private MainWindow? _mainWindow;
    private ClipboardPickerWindow? _clipboardPicker;
    private DispatcherTimer? _watchdogTimer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, @"Local\XKeyWindowsSingleInstance", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _settings = AppSettings.Load();
        Directory.CreateDirectory(AppSettings.DataDirectory);

        try
        {
            InitializeEngine();
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"Không thể tải XKeyEngine.dll:\n{ex.Message}",
                "XKey — Lỗi khởi động",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        AppSettings.SyncRunOnStartupPathIfEnabled();

        _clipboard = new ClipboardService(_settings);
        _updater = new UpdateService(_settings);
        _tray = new TrayIconService();

        _clipboard.HotKeyPressed += prevHwnd => Dispatcher.Invoke(() => ToggleClipboardPicker(prevHwnd));

        _updater.StateChanged += state => Dispatcher.Invoke(() =>
        {
            if (state.Kind == UpdateStateKind.Available && state.Info != null)
            {
                _tray?.SetUpdateAvailable(state.Info.Version);
            }
            else if (state.Kind == UpdateStateKind.UpToDate)
            {
                _tray?.SetUpdateAvailable(null);
            }
        });
        _updater.UpdateDiscoveredInBackground += info => Dispatcher.Invoke(() => ShowUpdatePrompt(info));
        _updater.RequestAppShutdownForInstall += () => Dispatcher.Invoke(ShutdownCleanly);

        _tray.ToggleLanguageRequested += () => EngineBridge.XKeyToggleLanguage();
        _tray.InputTypeSelected += idx =>
        {
            _settings.InputType = idx;
            ApplyAndPersistSettings();
        };
        _tray.CodeTableSelected += idx =>
        {
            _settings.CodeTable = idx;
            ApplyAndPersistSettings();
        };
        _tray.QuickConvertRequested += RunQuickConvert;
        _tray.ClipboardPickerRequested += () => ToggleClipboardPicker(IntPtr.Zero);
        _tray.OpenSettingsRequested += ShowSettingsWindow;
        _tray.CheckUpdateRequested += () =>
        {
            ShowSettingsWindow("system");
            _ = _updater.CheckAsync(manual: true);
        };
        _tray.ExitRequested += ShutdownCleanly;

        _tray.Refresh(_settings);

        // Periodic watchdog to keep the keyboard hook alive across sleep/lock transitions.
        _watchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _watchdogTimer.Tick += (_, _) => EngineBridge.XKeyEnsureHookHealthy();
        _watchdogTimer.Start();

        _updater.StartPeriodicChecks();

        if (_settings.ShowUIOnStartup)
        {
            ShowSettingsWindow("typing");
        }
    }

    private void InitializeEngine()
    {
        EngineBridge.XKeyInit();

        if (File.Exists(AppSettings.MacroDataPath))
        {
            EngineBridge.LoadMacroData(File.ReadAllBytes(AppSettings.MacroDataPath));
        }
        if (File.Exists(AppSettings.SmartSwitchDataPath))
        {
            EngineBridge.LoadSmartSwitchData(File.ReadAllBytes(AppSettings.SmartSwitchDataPath));
        }

        EngineBridge.RegisterCallbacks(
            onStateChanged: (lang, codeTable) => Dispatcher.BeginInvoke(() =>
            {
                _settings.IsVietnamese = lang != 0;
                _settings.CodeTable = codeTable;
                _settings.Save();
                _tray?.Refresh(_settings);
                _mainWindow?.SyncFromSettings();
            }),
            onQuickConvert: () => Dispatcher.BeginInvoke(RunQuickConvert),
            onSmartSwitchDirty: () => Dispatcher.BeginInvoke(SaveSmartSwitchData));

        ApplyEngineConfig();
        EngineBridge.XKeyStartHook();
    }

    private void ApplyEngineConfig()
    {
        var cfg = _settings.ToEngineConfig();
        EngineBridge.XKeyApplyConfig(ref cfg);
        var conv = _settings.ToConvertConfig();
        EngineBridge.XKeySetConvertConfig(ref conv);
    }

    private void ApplyAndPersistSettings()
    {
        _settings.Save();
        ApplyEngineConfig();
        _clipboard?.ApplySettings();
        _updater?.StartPeriodicChecks();
        _tray?.Refresh(_settings);
        _mainWindow?.SyncFromSettings();
    }

    private void SaveMacroData()
    {
        try
        {
            var data = EngineBridge.SaveMacroData();
            File.WriteAllBytes(AppSettings.MacroDataPath, data);
        }
        catch
        {
            // Ignore write errors.
        }
    }

    private void SaveSmartSwitchData()
    {
        try
        {
            var data = EngineBridge.SaveSmartSwitchData();
            File.WriteAllBytes(AppSettings.SmartSwitchDataPath, data);
        }
        catch
        {
            // Ignore write errors.
        }
    }

    private void RunQuickConvert()
    {
        try
        {
            if (!System.Windows.Clipboard.ContainsText())
            {
                _tray?.ShowBalloon("XKey — Chuyển mã", "Không có văn bản trong clipboard!");
                return;
            }
            string raw = System.Windows.Clipboard.GetText();
            if (string.IsNullOrEmpty(raw)) return;
            string converted = EngineBridge.ConvertText(raw);
            System.Windows.Clipboard.SetText(converted);
            if (_settings.ConvertAlert)
            {
                _tray?.ShowBalloon("XKey — Chuyển mã thành công", "Kết quả đã được lưu vào clipboard.");
            }
        }
        catch
        {
            // Clipboard temporarily busy.
        }
    }

    private void ShowSettingsWindow(string pageKey)
    {
        if (_mainWindow == null)
        {
            _mainWindow = new MainWindow(
                _settings,
                _clipboard!,
                _updater!,
                ApplyAndPersistSettings,
                RunQuickConvert,
                () => ToggleClipboardPicker(IntPtr.Zero),
                SaveMacroData);
        }
        _mainWindow.SelectPage(pageKey);
        _mainWindow.SyncFromSettings();
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
    }

    private void ToggleClipboardPicker(IntPtr previousHwnd)
    {
        if (!_settings.ClipboardEnabled || _clipboard == null) return;
        _clipboardPicker ??= new ClipboardPickerWindow(_clipboard, _settings);

        if (_clipboardPicker.IsVisible)
        {
            _clipboardPicker.Hide();
            EngineBridge.XKeySetSuspended(0);
        }
        else
        {
            _clipboardPicker.ShowForWindow(previousHwnd);
        }
    }

    private void ShowUpdatePrompt(ReleaseInfo info)
    {
        string body = string.IsNullOrWhiteSpace(info.Notes)
            ? $"Phiên bản XKey {info.Version} đã sẵn sàng để tải về và cài đặt."
            : info.Notes.Trim();
        if (body.Length > 350) body = body[..350] + "…";

        var result = System.Windows.MessageBox.Show(
            $"{body}\n\nBạn có muốn cập nhật ngay không?",
            $"Đã có XKey {info.Version}",
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Information);

        if (result == MessageBoxResult.Yes)
        {
            ShowSettingsWindow("system");
            _ = _updater?.DownloadAndInstallAsync(info);
        }
        else if (result == MessageBoxResult.No)
        {
            _updater?.SkipVersion(info.Version);
        }
    }

    private void ShutdownCleanly()
    {
        _watchdogTimer?.Stop();
        EngineBridge.XKeyStopHook();
        SaveSmartSwitchData();
        _settings.Save();
        _clipboard?.Dispose();
        _updater?.Dispose();
        _tray?.Dispose();
        _mainWindow?.AllowForceClose();
        _mainWindow?.Close();
        _clipboardPicker?.Close();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }
}
