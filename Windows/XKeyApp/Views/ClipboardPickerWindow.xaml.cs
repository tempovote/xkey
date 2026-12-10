using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using XKey.Models;
using XKey.Native;
using XKey.Services;

namespace XKey.Views;

public partial class ClipboardPickerWindow : Window
{
    private sealed class ClipRowVm
    {
        public ClipItem Item { get; }
        public string DisplayText => Item.DisplayText;
        public string Subtitle => Item.Subtitle;
        public Visibility PinVisibility => Item.Pinned ? Visibility.Visible : Visibility.Collapsed;
        public Visibility StripVisibility => !Item.IsImage && !string.IsNullOrEmpty(Item.HtmlText)
            ? Visibility.Visible
            : Visibility.Collapsed;

        public ClipRowVm(ClipItem item) => Item = item;
    }

    private readonly ClipboardService _clipboard;
    private readonly AppSettings _settings;
    private IntPtr _previousHwnd;
    private List<ClipRowVm> _filtered = new();

    public ClipboardPickerWindow(ClipboardService clipboard, AppSettings settings)
    {
        InitializeComponent();
        _clipboard = clipboard;
        _settings = settings;
        _clipboard.ItemsChanged += () => Dispatcher.Invoke(RefreshList);

        PinTopToggle.IsChecked = _settings.ClipboardPinOnTop;
        AutoHideToggle.IsChecked = _settings.ClipboardAutoHide;
        Topmost = _settings.ClipboardPinOnTop;
    }

    public void ShowForWindow(IntPtr previousHwnd)
    {
        _previousHwnd = previousHwnd;
        SearchBox.Text = string.Empty;
        PinTopToggle.IsChecked = _settings.ClipboardPinOnTop;
        AutoHideToggle.IsChecked = _settings.ClipboardAutoHide;
        Topmost = _settings.ClipboardPinOnTop;

        RefreshList();
        Show();
        Activate();
        SearchBox.Focus();
    }

    private void RefreshList()
    {
        string q = ClipboardService.NormalizeForSearch(SearchBox.Text.Trim());
        var all = _clipboard.Items;
        CountLabel.Text = all.Count > 0 ? $"({all.Count} mục)" : "(trống)";

        IEnumerable<ClipItem> source = all;
        if (!string.IsNullOrEmpty(q))
        {
            source = all.Where(i => ClipboardService.NormalizeForSearch(i.Text).Contains(q, StringComparison.Ordinal));
        }

        _filtered = source.Select(i => new ClipRowVm(i)).ToList();
        ItemsList.ItemsSource = _filtered;
        if (_filtered.Count > 0)
        {
            ItemsList.SelectedIndex = 0;
        }
    }

    private void PickSelected()
    {
        if (ItemsList.SelectedItem is not ClipRowVm vm) return;
        Hide();
        EngineBridge.XKeySetSuspended(0);
        _clipboard.PasteItem(vm.Item, _previousHwnd);
    }

    private void Window_Activated(object sender, EventArgs e)
    {
        // Only suspend Vietnamese typing while the picker itself has focus.
        EngineBridge.XKeySetSuspended(1);
    }

    private void Window_Deactivated(object sender, EventArgs e)
    {
        EngineBridge.XKeySetSuspended(0);
        if (_settings.ClipboardAutoHide && IsVisible)
        {
            Hide();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) DragMove();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshList();

    private void ItemsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => PickSelected();

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (!string.IsNullOrEmpty(SearchBox.Text))
            {
                SearchBox.Text = string.Empty;
            }
            else
            {
                Hide();
                EngineBridge.XKeySetSuspended(0);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down && _filtered.Count > 0)
        {
            ItemsList.SelectedIndex = Math.Min(_filtered.Count - 1, ItemsList.SelectedIndex + 1);
            ItemsList.ScrollIntoView(ItemsList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up && _filtered.Count > 0)
        {
            ItemsList.SelectedIndex = Math.Max(0, ItemsList.SelectedIndex - 1);
            ItemsList.ScrollIntoView(ItemsList.SelectedItem);
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Enter or Key.Tab)
        {
            PickSelected();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.P && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (ItemsList.SelectedItem is ClipRowVm vm)
            {
                _clipboard.TogglePin(vm.Item);
            }
            e.Handled = true;
            return;
        }

        if (string.IsNullOrEmpty(SearchBox.Text) && e.Key >= Key.D1 && e.Key <= Key.D9)
        {
            int idx = e.Key - Key.D1;
            if (idx >= 0 && idx < _filtered.Count)
            {
                ItemsList.SelectedIndex = idx;
                PickSelected();
                e.Handled = true;
            }
        }
    }

    private void PinTopToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClipboardPinOnTop = PinTopToggle.IsChecked == true;
        _settings.Save();
        Topmost = _settings.ClipboardPinOnTop;
    }

    private void AutoHideToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClipboardAutoHide = AutoHideToggle.IsChecked == true;
        _settings.Save();
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e) => _clipboard.ClearUnpinned();

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        EngineBridge.XKeySetSuspended(0);
    }

    private void PinRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipRowVm vm })
        {
            _clipboard.TogglePin(vm.Item);
        }
    }

    private void StripRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipRowVm vm })
        {
            _clipboard.StripFormatting(vm.Item);
        }
    }

    private void RemoveRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: ClipRowVm vm })
        {
            _clipboard.Remove(vm.Item);
        }
    }
}
