using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using XKey.Models;
using XKey.Native;
using XKey.Services;

namespace XKey.Views;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly ClipboardService _clipboard;
    private readonly UpdateService _updater;
    private readonly Action _onSettingsChanged;
    private readonly Action _onQuickConvert;
    private readonly Action _onOpenClipboardPicker;
    private readonly Action _onMacrosChanged;

    private bool _suppressUiEvents;
    private bool _allowClose;
    private ReleaseInfo? _latestAvailable;

    public MainWindow(
        AppSettings settings,
        ClipboardService clipboard,
        UpdateService updater,
        Action onSettingsChanged,
        Action onQuickConvert,
        Action onOpenClipboardPicker,
        Action onMacrosChanged)
    {
        InitializeComponent();
        _settings = settings;
        _clipboard = clipboard;
        _updater = updater;
        _onSettingsChanged = onSettingsChanged;
        _onQuickConvert = onQuickConvert;
        _onOpenClipboardPicker = onOpenClipboardPicker;
        _onMacrosChanged = onMacrosChanged;

        CmbInputType.ItemsSource = AppSettings.InputTypeNames;
        CmbCodeTable.ItemsSource = AppSettings.CodeTableNames;
        CmbConvertFrom.ItemsSource = AppSettings.CodeTableNames;
        CmbConvertTo.ItemsSource = AppSettings.CodeTableNames;

        TxtAboutVersion.Text = $"Phiên bản {_updater.CurrentVersion} (Native C++ Engine + WPF .NET 8)";
        _updater.StateChanged += state => Dispatcher.Invoke(() => RenderUpdateState(state));

        SyncFromSettings();
        RefreshMacros();
        RenderUpdateState(_updater.State);
    }

    public void AllowForceClose() => _allowClose = true;

    public void SelectPage(string pageKey)
    {
        switch (pageKey)
        {
            case "macro": NavMacro.IsChecked = true; break;
            case "convert": NavConvert.IsChecked = true; break;
            case "clipboard": NavClipboard.IsChecked = true; break;
            case "system": NavSystem.IsChecked = true; break;
            case "about": NavAbout.IsChecked = true; break;
            default: NavTyping.IsChecked = true; break;
        }
    }

    public void SyncFromSettings()
    {
        _suppressUiEvents = true;
        try
        {
            ChkVietnamese.IsChecked = _settings.IsVietnamese;
            CmbInputType.SelectedIndex = Math.Clamp(_settings.InputType, 0, AppSettings.InputTypeNames.Length - 1);
            CmbCodeTable.SelectedIndex = Math.Clamp(_settings.CodeTable, 0, AppSettings.CodeTableNames.Length - 1);

            BtnSwitchHotkey.Content = AppSettings.FormatHotkey(_settings.SwitchKeyStatus);
            ChkBeep.IsChecked = (_settings.SwitchKeyStatus & 0x8000) != 0;

            ChkSpelling.IsChecked = _settings.CheckSpelling;
            ChkRestoreWrong.IsChecked = _settings.RestoreIfWrongSpelling;
            ChkTempOffSpelling.IsChecked = _settings.TempOffSpelling;
            ChkAllowZFWJ.IsChecked = _settings.AllowZFWJ;
            ChkModernOrtho.IsChecked = _settings.ModernOrthography;
            ChkFreeMark.IsChecked = _settings.FreeMark;
            ChkQuickTelex.IsChecked = _settings.QuickTelex;
            ChkQuickStart.IsChecked = _settings.QuickStartConsonant;
            ChkQuickEnd.IsChecked = _settings.QuickEndConsonant;
            ChkUpperFirst.IsChecked = _settings.UpperCaseFirstChar;
            ChkFixBrowser.IsChecked = _settings.FixRecommendBrowser;
            ChkTempOffAlt.IsChecked = _settings.TempOffByAlt;
            ChkOtherLanguage.IsChecked = _settings.OtherLanguage;

            ChkRestoreWrong.IsEnabled = _settings.CheckSpelling;
            ChkTempOffSpelling.IsEnabled = _settings.CheckSpelling;
            ChkAllowZFWJ.IsEnabled = _settings.CheckSpelling;

            ChkUseMacro.IsChecked = _settings.UseMacro;
            ChkMacroEnglish.IsChecked = _settings.UseMacroInEnglishMode;
            ChkAutoCapsMacro.IsChecked = _settings.AutoCapsMacro;

            CmbConvertFrom.SelectedIndex = Math.Clamp(_settings.ConvertFromCode, 0, AppSettings.CodeTableNames.Length - 1);
            CmbConvertTo.SelectedIndex = Math.Clamp(_settings.ConvertToCode, 0, AppSettings.CodeTableNames.Length - 1);
            CmbConvertCase.SelectedIndex = Math.Clamp(_settings.ConvertCaseMode, 0, 4);
            ChkConvertRemoveMark.IsChecked = _settings.ConvertRemoveMark;
            ChkConvertAlert.IsChecked = _settings.ConvertAlert;
            BtnConvertHotkey.Content = AppSettings.FormatHotkey(_settings.ConvertHotKey);

            ChkClipEnabled.IsChecked = _settings.ClipboardEnabled;
            BtnClipHotkey.Content = AppSettings.FormatHotkey(_settings.ClipboardHotKey);
            TxtClipMax.Text = _settings.ClipboardMaxItems.ToString();
            ChkClipPinTop.IsChecked = _settings.ClipboardPinOnTop;
            ChkClipAutoHide.IsChecked = _settings.ClipboardAutoHide;

            ChkRunOnStartup.IsChecked = AppSettings.IsRunOnStartupEnabled();
            ChkShowOnStartup.IsChecked = _settings.ShowUIOnStartup;
            ChkGrayIcon.IsChecked = _settings.GrayIcon;
            ChkSmartSwitch.IsChecked = _settings.UseSmartSwitchKey;
            ChkRememberCode.IsChecked = _settings.RememberCode;
            ChkStepByStep.IsChecked = _settings.SendKeyStepByStep;
            ChkAutoCheck.IsChecked = _settings.AutoCheckUpdate;
            ChkAutoInstall.IsChecked = _settings.AutoInstallUpdate;
            ChkAutoInstall.IsEnabled = _settings.AutoCheckUpdate;

            SidebarStatusText.Text = _settings.IsVietnamese ? "Đang bật: Tiếng Việt" : "Đang bật: English";
            SidebarHookText.Text = EngineBridge.XKeyIsHookRunning() != 0
                ? "Hook bàn phím: Hoạt động"
                : "Hook bàn phím: Tạm dừng";
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void PushUiToSettings()
    {
        if (_suppressUiEvents) return;

        _settings.IsVietnamese = ChkVietnamese.IsChecked == true;
        if (CmbInputType.SelectedIndex >= 0) _settings.InputType = CmbInputType.SelectedIndex;
        if (CmbCodeTable.SelectedIndex >= 0) _settings.CodeTable = CmbCodeTable.SelectedIndex;

        if (ChkBeep.IsChecked == true) _settings.SwitchKeyStatus |= 0x8000;
        else _settings.SwitchKeyStatus &= ~0x8000;

        _settings.CheckSpelling = ChkSpelling.IsChecked == true;
        _settings.RestoreIfWrongSpelling = ChkRestoreWrong.IsChecked == true;
        _settings.TempOffSpelling = ChkTempOffSpelling.IsChecked == true;
        _settings.AllowZFWJ = ChkAllowZFWJ.IsChecked == true;
        _settings.ModernOrthography = ChkModernOrtho.IsChecked == true;
        _settings.FreeMark = ChkFreeMark.IsChecked == true;
        _settings.QuickTelex = ChkQuickTelex.IsChecked == true;
        _settings.QuickStartConsonant = ChkQuickStart.IsChecked == true;
        _settings.QuickEndConsonant = ChkQuickEnd.IsChecked == true;
        _settings.UpperCaseFirstChar = ChkUpperFirst.IsChecked == true;
        _settings.FixRecommendBrowser = ChkFixBrowser.IsChecked == true;
        _settings.TempOffByAlt = ChkTempOffAlt.IsChecked == true;
        _settings.OtherLanguage = ChkOtherLanguage.IsChecked == true;

        _settings.UseMacro = ChkUseMacro.IsChecked == true;
        _settings.UseMacroInEnglishMode = ChkMacroEnglish.IsChecked == true;
        _settings.AutoCapsMacro = ChkAutoCapsMacro.IsChecked == true;

        if (CmbConvertFrom.SelectedIndex >= 0) _settings.ConvertFromCode = CmbConvertFrom.SelectedIndex;
        if (CmbConvertTo.SelectedIndex >= 0) _settings.ConvertToCode = CmbConvertTo.SelectedIndex;
        if (CmbConvertCase.SelectedIndex >= 0) _settings.ConvertCaseMode = CmbConvertCase.SelectedIndex;
        _settings.ConvertRemoveMark = ChkConvertRemoveMark.IsChecked == true;
        _settings.ConvertAlert = ChkConvertAlert.IsChecked == true;

        _settings.ClipboardEnabled = ChkClipEnabled.IsChecked == true;
        _settings.ClipboardPinOnTop = ChkClipPinTop.IsChecked == true;
        _settings.ClipboardAutoHide = ChkClipAutoHide.IsChecked == true;

        _settings.ShowUIOnStartup = ChkShowOnStartup.IsChecked == true;
        _settings.GrayIcon = ChkGrayIcon.IsChecked == true;
        _settings.UseSmartSwitchKey = ChkSmartSwitch.IsChecked == true;
        _settings.RememberCode = ChkRememberCode.IsChecked == true;
        _settings.SendKeyStepByStep = ChkStepByStep.IsChecked == true;
        _settings.AutoCheckUpdate = ChkAutoCheck.IsChecked == true;
        _settings.AutoInstallUpdate = ChkAutoInstall.IsChecked == true;

        _onSettingsChanged();
        SyncFromSettings();
    }

    private void RefreshMacros()
    {
        MacroListView.ItemsSource = EngineBridge.GetAllMacros();
    }

    private void RenderUpdateState(UpdateState state)
    {
        PanelUpdateAvailable.Visibility = Visibility.Collapsed;
        PanelUpdateProgress.Visibility = Visibility.Collapsed;
        BtnCheckUpdate.IsEnabled = true;

        TxtUpdateLastCheck.Text = _settings.LastUpdateCheckUtc.HasValue
            ? $"Kiểm tra lần cuối: {_settings.LastUpdateCheckUtc.Value.ToLocalTime():HH:mm dd/MM/yyyy}"
            : string.Empty;

        switch (state.Kind)
        {
            case UpdateStateKind.Idle:
                TxtUpdateStatus.Text = $"Phiên bản hiện tại {_updater.CurrentVersion}.";
                break;
            case UpdateStateKind.Checking:
                TxtUpdateStatus.Text = "Đang kiểm tra cập nhật…";
                BtnCheckUpdate.IsEnabled = false;
                break;
            case UpdateStateKind.UpToDate:
                TxtUpdateStatus.Text = $"Bạn đang dùng bản mới nhất ({_updater.CurrentVersion}).";
                break;
            case UpdateStateKind.Available when state.Info != null:
                _latestAvailable = state.Info;
                TxtUpdateStatus.Text = $"Đã có bản mới: {state.Info.Version}.";
                TxtUpdateNewVer.Text = $"Phiên bản {state.Info.Version} đã sẵn sàng.";
                TxtUpdateNotes.Text = string.IsNullOrWhiteSpace(state.Info.Notes)
                    ? "Bấm Cập nhật ngay để tự động tải về và cài đặt."
                    : state.Info.Notes.Trim();
                BtnInstallUpdate.Visibility = string.IsNullOrEmpty(state.Info.DownloadUrl)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                PanelUpdateAvailable.Visibility = Visibility.Visible;
                break;
            case UpdateStateKind.Downloading when state.Info != null:
                _latestAvailable = state.Info;
                int pct = (int)Math.Round(state.Progress * 100);
                TxtUpdateStatus.Text = $"Đang tải bản {state.Info.Version} ({pct}%)…";
                UpdateProgressBar.IsIndeterminate = false;
                UpdateProgressBar.Value = pct;
                TxtUpdateProgressLabel.Text = $"Đang tải gói Windows… {pct}%";
                BtnCancelUpdate.Visibility = Visibility.Visible;
                BtnCheckUpdate.IsEnabled = false;
                PanelUpdateProgress.Visibility = Visibility.Visible;
                break;
            case UpdateStateKind.Installing when state.Info != null:
                TxtUpdateStatus.Text = $"Đang cài đặt bản {state.Info.Version}…";
                UpdateProgressBar.IsIndeterminate = true;
                TxtUpdateProgressLabel.Text = "Đang xác minh SHA-256, giải nén và khởi động lại…";
                BtnCancelUpdate.Visibility = Visibility.Collapsed;
                BtnCheckUpdate.IsEnabled = false;
                PanelUpdateProgress.Visibility = Visibility.Visible;
                break;
            case UpdateStateKind.Failed:
                TxtUpdateStatus.Text = state.Message ?? "Không kiểm tra được cập nhật.";
                break;
        }
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageTyping == null) return;
        string? tag = (sender as System.Windows.Controls.RadioButton)?.Tag as string;
        PageTyping.Visibility = tag == "typing" ? Visibility.Visible : Visibility.Collapsed;
        PageMacro.Visibility = tag == "macro" ? Visibility.Visible : Visibility.Collapsed;
        PageConvert.Visibility = tag == "convert" ? Visibility.Visible : Visibility.Collapsed;
        PageClipboard.Visibility = tag == "clipboard" ? Visibility.Visible : Visibility.Collapsed;
        PageSystem.Visibility = tag == "system" ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = tag == "about" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SettingChanged(object sender, RoutedEventArgs e) => PushUiToSettings();
    private void SettingSelectionChanged(object sender, SelectionChangedEventArgs e) => PushUiToSettings();

    private void RunOnStartup_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        AppSettings.SetRunOnStartup(ChkRunOnStartup.IsChecked == true);
    }

    private void RecordSwitchHotkey_Click(object sender, RoutedEventArgs e)
    {
        _clipboard.SuspendHotKey();
        try
        {
            var dlg = new HotkeyRecorderWindow(_settings.SwitchKeyStatus, allowModifierOnly: true) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _settings.SwitchKeyStatus = dlg.RecordedHotkey;
                _onSettingsChanged();
                SyncFromSettings();
            }
        }
        finally
        {
            _clipboard.ResumeHotKey();
        }
    }

    private void RecordConvertHotkey_Click(object sender, RoutedEventArgs e)
    {
        _clipboard.SuspendHotKey();
        try
        {
            var dlg = new HotkeyRecorderWindow(_settings.ConvertHotKey, allowModifierOnly: true) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _settings.ConvertHotKey = dlg.RecordedHotkey;
                _onSettingsChanged();
                SyncFromSettings();
            }
        }
        finally
        {
            _clipboard.ResumeHotKey();
        }
    }

    private void RecordClipHotkey_Click(object sender, RoutedEventArgs e)
    {
        _clipboard.SuspendHotKey();
        try
        {
            var dlg = new HotkeyRecorderWindow(_settings.ClipboardHotKey, allowModifierOnly: false) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _settings.ClipboardHotKey = dlg.RecordedHotkey;
                _onSettingsChanged();
                SyncFromSettings();
            }
        }
        finally
        {
            _clipboard.ResumeHotKey();
        }
    }

    private void ClipMax_LostFocus(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TxtClipMax.Text.Trim(), out int val))
        {
            _settings.ClipboardMaxItems = Math.Clamp(val, 10, 100);
            _onSettingsChanged();
        }
        TxtClipMax.Text = _settings.ClipboardMaxItems.ToString();
    }

    private void AddMacro_Click(object sender, RoutedEventArgs e)
    {
        string key = TxtMacroKey.Text.Trim();
        string content = TxtMacroContent.Text;
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(content)) return;
        EngineBridge.AddMacro(key, content);
        TxtMacroKey.Text = string.Empty;
        TxtMacroContent.Text = string.Empty;
        _onMacrosChanged();
        RefreshMacros();
    }

    private void DeleteMacro_Click(object sender, RoutedEventArgs e)
    {
        if (MacroListView.SelectedItem is MacroEntry entry)
        {
            EngineBridge.DeleteMacro(entry.Text);
            _onMacrosChanged();
            RefreshMacros();
        }
    }

    private void ImportMacro_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Nhập bảng gõ tắt",
            Filter = "Tệp văn bản (*.txt)|*.txt|Tất cả (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) == true)
        {
            EngineBridge.ImportMacros(dlg.FileName, append: true);
            _onMacrosChanged();
            RefreshMacros();
        }
    }

    private void ExportMacro_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Xuất bảng gõ tắt",
            FileName = "xkey-macros.txt",
            Filter = "Tệp văn bản (*.txt)|*.txt"
        };
        if (dlg.ShowDialog(this) == true)
        {
            EngineBridge.ExportMacros(dlg.FileName);
        }
    }

    private void RunQuickConvert_Click(object sender, RoutedEventArgs e) => _onQuickConvert();
    private void OpenClipPicker_Click(object sender, RoutedEventArgs e) => _onOpenClipboardPicker();
    private void ClearClipHistory_Click(object sender, RoutedEventArgs e) => _clipboard.ClearUnpinned();

    private void CheckUpdate_Click(object sender, RoutedEventArgs e) => _ = _updater.CheckAsync(manual: true);
    private void OpenReleasePage_Click(object sender, RoutedEventArgs e)
    {
        if (_latestAvailable != null) _updater.OpenReleasePage(_latestAvailable);
    }
    private void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_latestAvailable != null) _ = _updater.DownloadAndInstallAsync(_latestAvailable);
    }
    private void CancelUpdate_Click(object sender, RoutedEventArgs e) => _updater.CancelDownload();

    private void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        var res = System.Windows.MessageBox.Show(
            this,
            "Bạn có chắc chắn muốn khôi phục toàn bộ cài đặt về mặc định?",
            "Khôi phục mặc định",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (res != MessageBoxResult.Yes) return;

        var fresh = new AppSettings();
        _settings.IsVietnamese = fresh.IsVietnamese;
        _settings.InputType = fresh.InputType;
        _settings.CodeTable = fresh.CodeTable;
        _settings.SwitchKeyStatus = fresh.SwitchKeyStatus;
        _settings.CheckSpelling = fresh.CheckSpelling;
        _settings.ModernOrthography = fresh.ModernOrthography;
        _settings.FreeMark = fresh.FreeMark;
        _settings.QuickTelex = fresh.QuickTelex;
        _settings.RestoreIfWrongSpelling = fresh.RestoreIfWrongSpelling;
        _settings.FixRecommendBrowser = fresh.FixRecommendBrowser;
        _settings.UpperCaseFirstChar = fresh.UpperCaseFirstChar;
        _settings.TempOffSpelling = fresh.TempOffSpelling;
        _settings.AllowZFWJ = fresh.AllowZFWJ;
        _settings.QuickStartConsonant = fresh.QuickStartConsonant;
        _settings.QuickEndConsonant = fresh.QuickEndConsonant;
        _settings.TempOffByAlt = fresh.TempOffByAlt;
        _settings.OtherLanguage = fresh.OtherLanguage;
        _settings.UseMacro = fresh.UseMacro;
        _settings.UseMacroInEnglishMode = fresh.UseMacroInEnglishMode;
        _settings.AutoCapsMacro = fresh.AutoCapsMacro;
        _settings.UseSmartSwitchKey = fresh.UseSmartSwitchKey;
        _settings.RememberCode = fresh.RememberCode;
        _settings.SendKeyStepByStep = fresh.SendKeyStepByStep;
        _settings.GrayIcon = fresh.GrayIcon;
        _settings.ShowUIOnStartup = fresh.ShowUIOnStartup;

        _onSettingsChanged();
        SyncFromSettings();
    }
}
