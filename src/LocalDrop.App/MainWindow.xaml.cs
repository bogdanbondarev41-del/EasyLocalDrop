using System;
using System.Collections.Specialized;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalDrop.App.Controls;
using LocalDrop.App.ViewModels;
using LocalDrop.Core;
using Microsoft.Win32;
using QRCoder;

namespace LocalDrop.App;

public partial class MainWindow : Window
{
    private const int LargePasteThreshold = 180_000;
    private const int QrTargetPixels = 252;
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".webp",
        ".tif", ".tiff", ".ico", ".heic", ".heif", ".avif"
    };

    private readonly LocalDropHost _host;
    private readonly ObservableCollection<TransferVm> _transferVms = new();
    private readonly Dictionary<string, TransferVm> _transferMap = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _secondTimer;
    private readonly DispatcherTimer _transferTimer;
    private readonly DispatcherTimer _toastTimer;

    private AppSnapshot? _snapshot;
    private string _itemsSignature = "";
    private string _devicesSignature = "";
    private string _targetsSignature = "";
    private string _pairingUiSignature = "";
    private string? _targetDeviceId;
    private string _currentView = "transfer";
    private string _lastTabView = "transfer";
    private HashSet<string> _knownDeviceIds = new(StringComparer.Ordinal);
    private bool _hasInitialSnapshot;
    private bool _isLoaded;
    private bool _exitRequested;
    private int _refreshPending;
    private bool _trayHintShown;
    private string _lastTrayText = "";
    private string? _previewItemId;
    private string? _shownPairRequestId;
    private bool _updatingSettings;
    private string _lastAppliedThemeKey = "";
    private bool _refreshingUi;
    private bool _themeChangedDuringRefresh;
    private readonly HashSet<string> _knownItemIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _animateItemIds = new(StringComparer.Ordinal);
    private bool _hasInitialItemsSnapshot;
    private int _trayBalloonCount;
    private string _lastTrayBalloon = "";
    private bool _windowInitialized;

    private bool _textSendBusy;
    private string? _pendingLargeText;
    private string? _pendingLargeFilePath;
    private string? _pendingLargeTitle;
    private long _pendingLargeSize;

    private Action? _confirmAction;
    private System.Windows.Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private bool _ownsTrayIcon;

    public MainWindow(LocalDropHost host)
    {
        _host = host;
        InitializeComponent();
        VersionText.Text = $"EasyLocalDrop {LocalDropHost.Version} · работает локально";
        TransfersList.ItemsSource = _transferVms;

        _secondTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _secondTimer.Tick += SecondTimer_Tick;
        _transferTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
        _transferTimer.Tick += TransferTimer_Tick;
        _toastTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3.3) };
        _toastTimer.Tick += (_, _) => HideToastAnimated();

        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        _host.Changed += Host_Changed;
        _host.Notice += Host_Notice;
        _host.IncomingText += Host_IncomingText;
    }

    // ---------------------------------------------------------------------
    // Brushes / tiny helpers
    // ---------------------------------------------------------------------

    private Brush Br(string key) => (Brush)FindResource(key);
    private Style Sty(string key) => (Style)FindResource(key);

    private static StackPanel IconText(Geometry iconData, string text, double iconSize = 15, double fontSize = 13, double gap = 7)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new IconView
        {
            Data = iconData,
            Width = iconSize,
            Height = iconSize,
            VerticalAlignment = VerticalAlignment.Center
        });
        stack.Children.Add(new TextBlock
        {
            Text = text,
            Margin = new Thickness(gap, 0, 0, 0),
            FontSize = fontSize,
            VerticalAlignment = VerticalAlignment.Center
        });
        return stack;
    }

    private Button MakeActionButton(string label, Geometry iconData, bool danger, Action onClick, bool enabled = true, string? tooltip = null)
    {
        var button = new Button
        {
            Style = Sty(danger ? "RowActionDanger" : "RowAction"),
            Content = IconText(iconData, label, 14, 12.5, 6),
            MinHeight = 30,
            Padding = new Thickness(7, 0, 7, 0),
            Margin = new Thickness(0, 0, 2, 0),
            IsEnabled = enabled
        };
        if (tooltip is not null) button.ToolTip = tooltip;
        AutomationProperties.SetName(button, label);
        button.Click += (_, _) => onClick();
        return button;
    }

    private static bool IsImageItem(ItemInfo item) =>
        item.Kind == "file" && ImageExtensions.Contains(Path.GetExtension(item.Name ?? ""));

    private StackPanel BuildItemActions(ItemInfo item, bool includeDelete)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        if (item.Kind == "text")
        {
            actions.Children.Add(MakeActionButton("Скопировать", IconGeometries.Copy, false,
                () => _ = CopyTextFromItemAsync(item), item.Available,
                item.Available ? "Скопировать весь текст в буфер обмена" : "Текст недоступен"));
            actions.Children.Add(MakeActionButton("Открыть", IconGeometries.ExternalLink, false,
                () => OpenItem(item), item.Available,
                item.Available ? "Открыть в приложении по умолчанию" : "Текст недоступен"));
        }
        else if (IsImageItem(item))
        {
            actions.Children.Add(MakeActionButton("Посмотреть", IconGeometries.Eye, false,
                () => ShowImagePreview(item), item.Available,
                item.Available ? "Посмотреть фото в EasyLocalDrop" : "Фото недоступно"));
            actions.Children.Add(MakeActionButton("Скопировать", IconGeometries.Copy, false,
                () => CopyFileFromItem(item), item.Available,
                item.Available ? "Скопировать фото в буфер обмена" : "Файл недоступен"));
            actions.Children.Add(MakeActionButton("В папке", IconGeometries.FolderOpen, false,
                () => ShowInFolder(item), item.Available, "Показать файл в Проводнике"));
        }
        else
        {
            actions.Children.Add(MakeActionButton("Открыть", IconGeometries.ExternalLink, false,
                () => OpenItem(item), item.Available,
                item.Available ? "Открыть в приложении по умолчанию" : "Файл недоступен"));
            actions.Children.Add(MakeActionButton("Скопировать", IconGeometries.Copy, false,
                () => CopyFileFromItem(item), item.Available,
                item.Available ? "Скопировать файл в буфер обмена" : "Файл недоступен"));
            actions.Children.Add(MakeActionButton("В папке", IconGeometries.FolderOpen, false,
                () => ShowInFolder(item), item.Available, "Показать файл в Проводнике"));
        }
        if (includeDelete)
        {
            var unmanagedOriginal = item.Kind == "file" && item.Direction == "out" && !item.Managed;
            var archive = item.FolderArchive;
            actions.Children.Add(MakeActionButton(unmanagedOriginal || archive ? "Убрать" : "Удалить", IconGeometries.Trash2, true,
                () => RequestDeleteItem(item), !item.Active,
                item.Active ? "Идёт передача — сначала отмените её"
                    : archive ? "Убрать архив из истории; исходная папка на компьютере останется"
                    : unmanagedOriginal ? "Убрать из истории; оригинал файла останется"
                    : "Удалить из истории и с диска"));
        }
        return actions;
    }

    private void ShowToast(string message, bool error = false)
    {
        _toastTimer.Stop();
        ToastText.Text = message;
        ToastBorder.BorderBrush = Br(error ? "DangerBrush" : "LineStrongBrush");
        ToastBorder.Visibility = Visibility.Visible;
        // Base values are the final state; the animation only plays the entrance.
        ToastBorder.Opacity = 1;
        ToastTranslate.Y = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToastBorder.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        ToastTranslate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        _toastTimer.Interval = error ? TimeSpan.FromSeconds(4.6) : TimeSpan.FromSeconds(3.3);
        _toastTimer.Start();
    }

    private void HideToastAnimated()
    {
        _toastTimer.Stop();
        if (ToastBorder.Visibility != Visibility.Visible) return;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) =>
        {
            if (_toastTimer.IsEnabled) return;
            ToastBorder.Visibility = Visibility.Collapsed;
            ToastBorder.Opacity = 1;
            ToastTranslate.Y = 0;
        };
        ToastBorder.BeginAnimation(OpacityProperty, fade);
    }

    private static void PlayArrivalAnimation(UIElement element)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        if (element.RenderTransform is not TranslateTransform translate || translate.IsFrozen)
        {
            translate = new TranslateTransform(0, 0);
            element.RenderTransform = translate;
        }
        translate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private bool WindowIsVisibleNow => IsVisible && WindowState != WindowState.Minimized;

    private void ShowTrayBalloon(string title, string text)
    {
        if (_tray is null) return;
        try
        {
            if (title.Length > 60) title = title[..60];
            if (text.Length > 240) text = text[..240] + "…";
            _tray.ShowBalloonTip(5000, title, text, System.Windows.Forms.ToolTipIcon.None);
            _trayBalloonCount++;
            _lastTrayBalloon = title + ": " + text;
        }
        catch
        {
            // Notification balloons are optional; the window still gets the in-app toast.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashWindowInfo
    {
        public uint Size;
        public IntPtr Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashWindowInfo info);

    private void FlashTaskbar()
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var info = new FlashWindowInfo
            {
                Size = (uint)Marshal.SizeOf<FlashWindowInfo>(),
                Window = handle,
                Flags = 0x00000003 | 0x0000000C, // FLASHW_ALL | FLASHW_TIMERNOFG
                Count = 3,
                Timeout = 0
            };
            FlashWindowEx(ref info);
        }
        catch
        {
            // Taskbar flashing is only a hint.
        }
    }

    private (Geometry Data, Brush Brush) ItemStatusVisual(ItemInfo item)
    {
        if (!item.Available) return (IconGeometries.CircleAlert, Br("DangerBrush"));
        if (item.Direction == "out")
        {
            if (item.Active) return (IconGeometries.RotateCw, Br("AccentBrush"));
            return item.DownloadedAt is not null
                ? (IconGeometries.CircleCheck, Br("OkBrush"))
                : (IconGeometries.Clock, Br("AccentBrush"));
        }
        return (IconGeometries.CircleCheck, Br("OkBrush"));
    }

    // ---------------------------------------------------------------------
    // Window lifecycle and tray
    // ---------------------------------------------------------------------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            var enabled = 1;
            if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
            }
        }
        catch
        {
            // Dark title bar is a nice-to-have; the window works without it.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        if (_windowInitialized)
        {
            // Window.Show() after Hide() can raise Loaded again; the tray and timers are already up.
            RefreshUi();
            return;
        }
        _windowInitialized = true;
        SetupTray();
        ShowView("transfer");
        ApplyTheme(_host.GetSnapshot().ThemeMode ?? "dark", force: true);
        RefreshUi();
        _secondTimer.Start();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _secondTimer.Stop();
        _transferTimer.Stop();
        _toastTimer.Stop();
        _host.Changed -= Host_Changed;
        _host.Notice -= Host_Notice;
        _host.IncomingText -= Host_IncomingText;
        DisposeTray();
        Application.Current.Shutdown();
    }

    private static System.Drawing.Icon? LoadEmbeddedTrayIcon()
    {
        try
        {
            var resource = Application.GetResourceStream(
                new Uri("pack://application:,,,/LocalDrop;component/Assets/app.ico", UriKind.Absolute));
            if (resource?.Stream is null) return null;
            using var stream = resource.Stream;
            return new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        catch (Exception ex)
        {
            AppLog.Error("Embedded tray icon load failed", ex);
            return null;
        }
    }

    private void SetupTray()
    {
        try
        {
            _trayIcon = LoadEmbeddedTrayIcon();
            _ownsTrayIcon = _trayIcon is not null;

            if (_trayIcon is null)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                {
                    _trayIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                    _ownsTrayIcon = _trayIcon is not null;
                }
            }
            if (_trayIcon is null)
            {
                _trayIcon = System.Drawing.SystemIcons.Application;
                _ownsTrayIcon = false;
            }

            var menu = new System.Windows.Forms.ContextMenuStrip();
            var openItem = new System.Windows.Forms.ToolStripMenuItem("Открыть EasyLocalDrop");
            openItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
            var folderItem = new System.Windows.Forms.ToolStripMenuItem("Открыть папку хранения");
            folderItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(OpenStorageFolder));
            var exitItem = new System.Windows.Forms.ToolStripMenuItem("Выход");
            exitItem.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ExitApplication));
            menu.Items.Add(openItem);
            menu.Items.Add(folderItem);
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add(exitItem);

            _tray = new System.Windows.Forms.NotifyIcon
            {
                Icon = _trayIcon,
                Text = "EasyLocalDrop",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.MouseClick += (_, args) =>
            {
                if (args.Button == System.Windows.Forms.MouseButtons.Left)
                {
                    Dispatcher.BeginInvoke(new Action(ShowFromTray));
                }
            };
            _tray.BalloonTipClicked += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
        }
        catch (Exception ex)
        {
            AppLog.Error("Tray initialization failed", ex);
            _tray = null;
        }
    }

    private void DisposeTray()
    {
        try
        {
            if (_tray is not null)
            {
                _tray.Visible = false;
                var menu = _tray.ContextMenuStrip;
                _tray.Dispose();
                _tray = null;
                menu?.Dispose();
            }
            if (_ownsTrayIcon)
            {
                _trayIcon?.Dispose();
            }
            _trayIcon = null;
            _ownsTrayIcon = false;
        }
        catch (Exception ex)
        {
            AppLog.Error("Tray dispose failed", ex);
        }
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exitRequested || _tray is null) return;
        e.Cancel = true;
        Hide();
        if (!_trayHintShown)
        {
            _trayHintShown = true;
            try
            {
                _tray.ShowBalloonTip(3500, "EasyLocalDrop остаётся в трее",
                    "Сервер и передачи продолжают работать. Нажмите на значок, чтобы открыть окно.",
                    System.Windows.Forms.ToolTipIcon.None);
            }
            catch
            {
                // Notification balloons are optional.
            }
        }
    }

    private async void ExitApplication()
    {
        if (_exitRequested) return;
        _exitRequested = true;
        _secondTimer.Stop();
        _transferTimer.Stop();
        try
        {
            await _host.StopAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("Server stop on exit failed", ex);
        }
        DisposeTray();
        Close();
    }

    public void PrepareForSystemShutdown()
    {
        _exitRequested = true;
        _secondTimer.Stop();
        _transferTimer.Stop();
        DisposeTray();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (ConfirmOverlay.Visibility == Visibility.Visible)
        {
            CloseConfirm();
            e.Handled = true;
        }
        else if (ImagePreviewOverlay.Visibility == Visibility.Visible)
        {
            CloseImagePreview();
            e.Handled = true;
        }
        else if (PairingOverlay.Visibility == Visibility.Visible)
        {
            ClosePairingOverlay();
            e.Handled = true;
        }
        else if (_currentView == "settings")
        {
            ShowView(_lastTabView);
            e.Handled = true;
        }
    }

    // ---------------------------------------------------------------------
    // Host events and throttled refresh
    // ---------------------------------------------------------------------

    private void Host_Changed()
    {
        if (!_isLoaded) return;
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            if (_isLoaded && !_exitRequested) RefreshUi();
        }));
    }

    private void Host_Notice(string message)
    {
        if (!_isLoaded) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_isLoaded) return;
            ShowErrorDialog("Ошибка EasyLocalDrop", message, BuildDiagnostic("LD-TRANSFER", message));
        }));
    }

    private void SecondTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isLoaded) return;
        ApplyTheme(_snapshot?.ThemeMode ?? "dark");
        if (_snapshot?.Pairing is not { } pairing) return;
        if (DateTimeOffset.UtcNow >= pairing.ExpiresAt)
        {
            var pairingVisible = PairingOverlay.Visibility == Visibility.Visible || _snapshot.Devices.Count == 0;
            if (pairingVisible)
            {
                _host.GetPairingInfo(forceNew: true);
                RefreshUi();
            }
        }
        else
        {
            UpdatePairingCountdown(pairing);
        }
    }

    private void TransferTimer_Tick(object? sender, EventArgs e)
    {
        if (!_isLoaded || _exitRequested) return;
        try
        {
            var s = _host.GetSnapshot();
            _snapshot = s;
            SyncTransfers(s.Transfers);
            if (s.Transfers.Count == 0)
            {
                _transferTimer.Stop();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Transfer UI tick failed", ex);
        }
    }

    // ---------------------------------------------------------------------
    // Main refresh
    // ---------------------------------------------------------------------

    private void RefreshUi()
    {
        if (_refreshingUi) return;
        _refreshingUi = true;
        try
        {
            RefreshUiCore();
        }
        finally
        {
            _refreshingUi = false;
        }
        if (_themeChangedDuringRefresh)
        {
            _themeChangedDuringRefresh = false;
            Dispatcher.BeginInvoke(new Action(RefreshUi));
        }
    }

    private void RefreshUiCore()
    {
        if (!_isLoaded || _exitRequested) return;
        AppSnapshot s;
        try
        {
            s = _host.GetSnapshot();
        }
        catch (Exception ex)
        {
            AppLog.Error("Snapshot failed", ex);
            return;
        }
        _snapshot = s;

        var currentIds = s.Devices.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        if (_hasInitialSnapshot)
        {
            var added = s.Devices.Where(d => !_knownDeviceIds.Contains(d.Id)).ToList();
            if (added.Count > 0)
            {
                foreach (var d in added) ShowToast("Подключено: " + d.Name);
                if (PairingOverlay.Visibility == Visibility.Visible) ClosePairingOverlay(silent: true);
            }
        }
        _knownDeviceIds = currentIds;
        _hasInitialSnapshot = true;

        if (_targetDeviceId is null || s.Devices.All(d => d.Id != _targetDeviceId))
        {
            _targetDeviceId = (s.Devices.FirstOrDefault(d => d.Online) ?? s.Devices.FirstOrDefault())?.Id;
        }

        var hasDevices = s.Devices.Count > 0;
        NoDevicesPanel.Visibility = hasDevices ? Visibility.Collapsed : Visibility.Visible;
        SendPanel.Visibility = hasDevices ? Visibility.Visible : Visibility.Collapsed;

        var targetSignature = string.Join("|", s.Devices.Select(d => $"{d.Id}:{d.Online}:{d.Name}")) + "|T:" + (_targetDeviceId ?? "");
        if (targetSignature != _targetsSignature)
        {
            _targetsSignature = targetSignature;
            RebuildTargets(s);
        }
        var target = s.Devices.FirstOrDefault(d => d.Id == _targetDeviceId);
        if (target is { Online: false })
        {
            TargetHint.Text = "Устройство не в сети. Материалы подождут его в истории.";
            TargetHint.Visibility = Visibility.Visible;
        }
        else
        {
            TargetHint.Visibility = Visibility.Collapsed;
        }

        UpdateComposerState();

        SyncTransfers(s.Transfers);
        var activeCount = s.Transfers.Count;
        ActiveTransfersSection.Visibility = activeCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        TransferCountText.Text = activeCount > 0 ? activeCount.ToString() : "";
        if (activeCount > 0)
        {
            if (!_transferTimer.IsEnabled) _transferTimer.Start();
        }
        else if (_transferTimer.IsEnabled)
        {
            _transferTimer.Stop();
        }

        var items = s.Items;
        if (_previewItemId is not null && items.All(i => i.Id != _previewItemId))
        {
            CloseImagePreview();
        }
        if (!_hasInitialItemsSnapshot)
        {
            foreach (var i in items) _knownItemIds.Add(i.Id);
            _hasInitialItemsSnapshot = true;
        }
        else
        {
            var fresh = items.Where(i => !_knownItemIds.Contains(i.Id)).ToList();
            if (fresh.Count > 0)
            {
                foreach (var i in fresh) _knownItemIds.Add(i.Id);
                var incoming = fresh.Where(i => i.Direction == "in").ToList();
                foreach (var i in incoming) _animateItemIds.Add(i.Id);
                // A text that was auto-copied is already announced by Host_IncomingText
                // (with the clipboard confirmation), so don't double-toast it here.
                var toAnnounce = incoming.Where(i => !(i.Kind == "text" && _host.CopyIncomingTextEnabled)).ToList();
                if (toAnnounce.Count > 0)
                {
                    var first = toAnnounce[0];
                    var message = toAnnounce.Count == 1
                        ? (first.Kind == "text" ? "Получен текст: " : "Получен файл: ") + first.Name
                        : $"Получено материалов: {toAnnounce.Count} — первый «{first.Name}»";
                    if (WindowIsVisibleNow) ShowToast(message);
                    if (!IsActive || !WindowIsVisibleNow) ShowTrayBalloon("EasyLocalDrop", message);
                    if (!IsActive) FlashTaskbar();
                }
            }
        }
        var itemsSignature = string.Join("\n", items.Select(i =>
            $"{i.Id}|{i.Kind}|{i.Direction}|{i.DownloadedAt?.UtcTicks}|{i.Active}|{i.Available}|{i.Managed}|{i.DeviceId}|{i.DeviceName}|{i.Name}|{i.Size}|{i.Snippet}"));
        if (itemsSignature != _itemsSignature)
        {
            _itemsSignature = itemsSignature;
            RebuildHistory(items);
            RebuildRecent(items);
            _animateItemIds.Clear();
        }
        UpdateHistorySummary(items);

        var devicesSignature = string.Join("\n", s.Devices.Select(d =>
            $"{d.Id}|{d.Name}|{d.Online}|{d.PairedAt.UtcTicks}|{(d.Online ? 0 : d.LastSeenAt.ToUnixTimeSeconds() / 60)}"));
        if (devicesSignature != _devicesSignature)
        {
            _devicesSignature = devicesSignature;
            RebuildDevices(s.Devices);
        }
        UpdateDevicesSummary(s.Devices);
        UpdateClearButtons(items, activeCount);
        UpdateSettings(s);
        UpdatePairingUi(s);
        UpdatePairingRequestUi(s);
        UpdateTrayText(s);
    }

    private void UpdateTrayText(AppSnapshot s)
    {
        if (_tray is null) return;
        string text;
        if (s.Transfers.Count > 0) text = "EasyLocalDrop — передач: " + s.Transfers.Count;
        else if (s.Devices.Count == 0) text = "EasyLocalDrop — ждёт подключения";
        else text = "EasyLocalDrop — работает";
        if (text.Length > 62) text = text[..62];
        if (text == _lastTrayText) return;
        _lastTrayText = text;
        try { _tray.Text = text; } catch { /* ignore */ }
    }

    // ---------------------------------------------------------------------
    // Target chips
    // ---------------------------------------------------------------------

    private void RebuildTargets(AppSnapshot s)
    {
        TargetChipsPanel.Children.Clear();
        foreach (var device in s.Devices)
        {
            var selected = device.Id == _targetDeviceId;
            var button = new Button
            {
                Style = Sty("BtnBase"),
                Tag = device.Id,
                MinHeight = 34,
                Height = 34,
                Padding = new Thickness(12, 0, 12, 0),
                Margin = new Thickness(0, 0, 8, 8),
                FontSize = 13,
                FontWeight = FontWeights.Normal,
                Background = Br(selected ? "Surface3Brush" : "Surface2Brush"),
                BorderBrush = Br(selected ? "AccentBrush" : "LineBrush"),
                Foreground = Br(selected ? "TextBrush" : "Text2Brush"),
                ToolTip = device.Online ? "В сети" : "Не в сети"
            };
            var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = Br(device.Online ? "OkBrush" : "Text3Brush"),
                VerticalAlignment = VerticalAlignment.Center
            });
            content.Children.Add(new TextBlock
            {
                Text = device.Name,
                FontSize = 13,
                Margin = new Thickness(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            button.Content = content;
            button.Click += TargetChip_Click;
            TargetChipsPanel.Children.Add(button);
        }
    }

    private void TargetChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            _targetDeviceId = id;
            RefreshUi();
        }
    }

    // ---------------------------------------------------------------------
    // Transfers
    // ---------------------------------------------------------------------

    private void SyncTransfers(IReadOnlyList<TransferInfo> transfers)
    {
        var activeIds = new HashSet<string>(transfers.Select(t => t.Id), StringComparer.Ordinal);
        foreach (var t in transfers)
        {
            if (!_transferMap.TryGetValue(t.Id, out var vm))
            {
                vm = new TransferVm(t.Id);
                _transferMap[t.Id] = vm;
                _transferVms.Add(vm);
            }
            vm.Update(t);
        }
        for (var i = _transferVms.Count - 1; i >= 0; i--)
        {
            var vm = _transferVms[i];
            if (activeIds.Contains(vm.Id)) continue;
            _transferMap.Remove(vm.Id);
            _transferVms.RemoveAt(i);
        }
    }

    private void CancelTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            if (_host.CancelTransfer(id))
            {
                ShowToast("Передача отменяется…");
            }
            RefreshUi();
        }
    }

    // ---------------------------------------------------------------------
    // Items: history and recent
    // ---------------------------------------------------------------------

    private void RebuildHistory(IReadOnlyList<ItemInfo> items)
    {
        HistoryList.Children.Clear();
        HistoryEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in items)
        {
            var card = BuildHistoryCard(item);
            HistoryList.Children.Add(card);
            if (_animateItemIds.Contains(item.Id)) PlayArrivalAnimation(card);
        }
    }

    private Border BuildHistoryCard(ItemInfo item)
    {
        var card = new Border
        {
            Background = Br("SurfaceBrush"),
            BorderBrush = Br("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 14, 8),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var root = new StackPanel();

        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconTile = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            Background = Br("Surface2Brush"),
            BorderBrush = Br("LineBrush"),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top
        };
        iconTile.Child = new IconView
        {
            Data = item.Direction == "out" ? IconGeometries.ArrowUp : IconGeometries.ArrowDown,
            Width = 17,
            Height = 17,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Br(item.Direction == "out" ? "AccentBrush" : "Text2Brush")
        };
        head.Children.Add(iconTile);

        var info = new StackPanel { Margin = new Thickness(11, 0, 0, 0) };
        Grid.SetColumn(info, 1);
        info.Children.Add(new TextBlock
        {
            Text = item.Name,
            FontSize = 14,
            FontWeight = FontWeights.Medium,
            Foreground = Br("TextBrush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19,
            ToolTip = item.Name
        });

        var (statusIcon, statusBrush) = ItemStatusVisual(item);
        var meta = new TextBlock
        {
            FontFamily = (FontFamily)FindResource("MonoFont"),
            FontSize = 10.5,
            Foreground = Br("Text3Brush"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
            Margin = new Thickness(0, 3, 0, 0)
        };
        meta.Inlines.Add(new Run(UiFormat.ItemKind(item) + " · " + UiFormat.Bytes(item.Size) + " · " + item.DeviceName + " · " + UiFormat.Time(item.CreatedAt)));
        meta.Inlines.Add(new Run(" · ") { Foreground = Br("Text3Brush") });
        meta.Inlines.Add(new Run(UiFormat.ItemStatus(item)) { Foreground = statusBrush, FontWeight = FontWeights.Medium });
        info.Children.Add(meta);
        head.Children.Add(info);
        root.Children.Add(head);

        if (item.Kind == "text" && !string.IsNullOrWhiteSpace(item.Snippet))
        {
            root.Children.Add(new TextBlock
            {
                Text = item.Snippet,
                FontSize = 12.5,
                Foreground = Br("Text2Brush"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18,
                MaxHeight = 37,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(47, 8, 0, 0)
            });
        }

        var actions = BuildItemActions(item, includeDelete: true);
        actions.Margin = new Thickness(39, 5, 0, 1);
        root.Children.Add(actions);

        card.Child = root;
        return card;
    }

    private void RebuildRecent(IReadOnlyList<ItemInfo> items)
    {
        var recent = items.Take(3).ToList();
        RecentSection.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentList.Children.Clear();
        foreach (var item in recent)
        {
            var row = new Border
            {
                Background = Br("SurfaceBrush"),
                BorderBrush = Br("LineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconTile = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(9),
                Background = Br("Surface2Brush")
            };
            iconTile.Child = new IconView
            {
                Data = item.Direction == "out" ? IconGeometries.ArrowUp : IconGeometries.ArrowDown,
                Width = 15,
                Height = 15,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Br(item.Direction == "out" ? "AccentBrush" : "Text2Brush")
            };
            grid.Children.Add(iconTile);

            var info = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(info, 1);
            info.Children.Add(new TextBlock
            {
                Text = item.Name,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                Foreground = Br("TextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                ToolTip = item.Name
            });
            info.Children.Add(new TextBlock
            {
                Text = UiFormat.ItemKind(item) + " · " + UiFormat.Bytes(item.Size) + " · " + UiFormat.Time(item.CreatedAt),
                Style = Sty("Meta"),
                FontSize = 10.5,
                Margin = new Thickness(0, 2, 0, 0)
            });
            grid.Children.Add(info);

            var (_, statusBrush) = ItemStatusVisual(item);
            var status = new TextBlock
            {
                Text = UiFormat.ItemStatus(item),
                FontSize = 11.5,
                Foreground = statusBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 0)
            };
            Grid.SetColumn(status, 2);
            grid.Children.Add(status);
            var rowContent = new StackPanel();
            rowContent.Children.Add(grid);
            var actions = BuildItemActions(item, includeDelete: true);
            actions.Margin = new Thickness(32, 5, 0, 0);
            rowContent.Children.Add(actions);
            row.Child = rowContent;
            RecentList.Children.Add(row);
            if (_animateItemIds.Contains(item.Id)) PlayArrivalAnimation(row);
        }
    }

    private void UpdateHistorySummary(IReadOnlyList<ItemInfo> items)
    {
        if (items.Count == 0)
        {
            HistorySummary.Text = "0 записей";
            return;
        }
        var incoming = items.Count(i => i.Direction == "in");
        var outgoing = items.Count - incoming;
        HistorySummary.Text = $"{items.Count} {UiFormat.Plural(items.Count, "запись", "записи", "записей")} · принято {incoming} · отправлено {outgoing}";
    }

    private void UpdateDevicesSummary(IReadOnlyList<DeviceInfo> devices)
    {
        if (devices.Count == 0)
        {
            DevicesSummary.Text = "0 устройств";
            return;
        }
        var online = devices.Count(d => d.Online);
        DevicesSummary.Text = $"{devices.Count} {UiFormat.Plural(devices.Count, "устройство", "устройства", "устройств")} · в сети {online}";
    }

    private void UpdateClearButtons(IReadOnlyList<ItemInfo> items, int activeTransfers)
    {
        var canClear = items.Count > 0 && activeTransfers == 0;
        ClearHistoryButton.IsEnabled = canClear;
        ClearHistorySettingsButton.IsEnabled = canClear;
        var tip = activeTransfers > 0 ? "Нельзя очистить, пока идёт передача" : "Очистить историю";
        ClearHistoryButton.ToolTip = tip;
        ClearHistorySettingsButton.ToolTip = tip;
    }

    private void OpenItem(ItemInfo item)
    {
        if (IsImageItem(item))
        {
            ShowImagePreview(item);
            return;
        }
        if (!File.Exists(item.StoredPath))
        {
            ShowToast("Файл недоступен — возможно, его переместили", true);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(item.StoredPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Open item failed", ex);
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.StoredPath}\"") { UseShellExecute = true });
            }
            catch (Exception fallbackEx)
            {
                AppLog.Error("Open item through Explorer failed", fallbackEx);
                ShowToast("Не удалось открыть материал", true);
            }
        }
    }

    private void ShowInFolder(ItemInfo item)
    {
        try
        {
            var path = item.StoredPath;
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
                else
                {
                    ShowToast("Файл недоступен", true);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Show in folder failed", ex);
            ShowToast("Не удалось открыть Проводник", true);
        }
    }

    private async Task CopyTextFromItemAsync(ItemInfo item)
    {
        if (!File.Exists(item.StoredPath))
        {
            ShowToast("Текст недоступен", true);
            return;
        }
        try
        {
            if (item.Size > 4 * 1024 * 1024) ShowToast("Копирую текст…");
            var text = await File.ReadAllTextAsync(item.StoredPath, Encoding.UTF8);
            Clipboard.SetDataObject(text, true);
            ShowToast("Текст скопирован в буфер обмена");
        }
        catch (Exception ex)
        {
            AppLog.Error("Copy text failed", ex);
            ShowToast("Не удалось скопировать текст", true);
        }
    }

    private static BitmapSource LoadImageBitmap(string path, int decodePixelWidth = 0)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.UriSource = new Uri(path, UriKind.Absolute);
        if (decodePixelWidth > 0) image.DecodePixelWidth = decodePixelWidth;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static (int Width, int Height) ReadImageDimensions(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        var frame = decoder.Frames[0];
        return (frame.PixelWidth, frame.PixelHeight);
    }

    private void CopyFileFromItem(ItemInfo item)
    {
        if (item.Kind != "file" || !File.Exists(item.StoredPath))
        {
            ShowToast("Файл недоступен", true);
            return;
        }
        try
        {
            var data = new DataObject();
            data.SetFileDropList(new StringCollection { item.StoredPath });
            var isImage = IsImageItem(item);
            var withImage = false;
            if (isImage)
            {
                try
                {
                    data.SetImage(LoadImageBitmap(item.StoredPath));
                    withImage = true;
                }
                catch (Exception ex)
                {
                    AppLog.Error("Image decode for clipboard failed", ex);
                }
            }
            Clipboard.SetDataObject(data, true);
            ShowToast(isImage && withImage ? "Фото скопировано в буфер обмена" : "Файл скопирован в буфер обмена");
        }
        catch (Exception ex)
        {
            AppLog.Error("Copy file failed", ex);
            ShowToast("Не удалось скопировать файл", true);
        }
    }

    private void ShowImagePreview(ItemInfo item)
    {
        if (!File.Exists(item.StoredPath))
        {
            ShowToast("Фото недоступно — возможно, его переместили", true);
            return;
        }
        try
        {
            var (pixelWidth, pixelHeight) = ReadImageDimensions(item.StoredPath);
            var image = LoadImageBitmap(item.StoredPath, pixelWidth > 1600 ? 1600 : 0);
            _previewItemId = item.Id;
            ImagePreviewImage.Source = image;
            ImagePreviewTitle.Text = item.Name;
            ImagePreviewTitle.ToolTip = item.Name;
            ImagePreviewMeta.Text =
                $"{UiFormat.Bytes(item.Size)} · {item.DeviceName} · {UiFormat.Time(item.CreatedAt)} · {pixelWidth}×{pixelHeight}";
            ImagePreviewCopyButton.IsEnabled = item.Available;
            ImagePreviewOverlay.Visibility = Visibility.Visible;
            ImagePreviewCloseButton.Focus();
        }
        catch (Exception ex)
        {
            AppLog.Error("Image preview failed", ex);
            ShowToast("Не удалось показать фото — формат не поддерживается", true);
        }
    }

    private void CloseImagePreview()
    {
        if (ImagePreviewOverlay.Visibility != Visibility.Visible) return;
        ImagePreviewOverlay.Visibility = Visibility.Collapsed;
        ImagePreviewImage.Source = null;
        _previewItemId = null;
    }

    private ItemInfo? CurrentPreviewItem()
    {
        if (_snapshot is null || _previewItemId is null) return null;
        return _snapshot.Items.FirstOrDefault(i => i.Id == _previewItemId);
    }

    private void ImagePreviewOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!ImagePreviewCard.IsMouseOver) CloseImagePreview();
    }

    private void CloseImagePreview_Click(object sender, RoutedEventArgs e) => CloseImagePreview();

    private void ImagePreviewCopy_Click(object sender, RoutedEventArgs e)
    {
        var item = CurrentPreviewItem();
        if (item is not null) CopyFileFromItem(item);
    }

    private void ImagePreviewFolder_Click(object sender, RoutedEventArgs e)
    {
        var item = CurrentPreviewItem();
        if (item is not null) ShowInFolder(item);
    }

    private void RequestDeleteItem(ItemInfo item)
    {
        if (item.Active)
        {
            ShowToast("Материал ещё передаётся — сначала отмените передачу", true);
            return;
        }
        var original = item.Kind == "file" && item.Direction == "out" && !item.Managed;
        string title, message;
        if (item.FolderArchive)
        {
            title = "Убрать архив папки из истории?";
            message = $"«{item.Name}» исчезнет из истории, временный ZIP удалится. Исходная папка на компьютере останется на месте.";
        }
        else if (original)
        {
            title = "Убрать из истории?";
            message = $"«{item.Name}» исчезнет из истории LocalDrop. Сам файл на компьютере останется на месте.";
        }
        else if (item.Kind == "file")
        {
            title = "Удалить файл?";
            message = $"«{item.Name}» будет удалён из истории и из папки хранения LocalDrop.";
        }
        else
        {
            title = "Удалить текст?";
            message = $"Текст «{item.Name}» будет удалён из истории. Сохранённая копия .txt тоже удалится.";
        }
        ShowConfirm(title, message, original || item.FolderArchive ? "Убрать" : "Удалить", () =>
        {
            var result = _host.DeleteItem(item.Id);
            ShowToast(result.Message, !result.Ok);
            RefreshUi();
        });
    }

    private void RequestClearHistory()
    {
        if (_snapshot is null) return;
        if (_snapshot.Transfers.Count > 0)
        {
            ShowToast("Есть активные передачи. Сначала отмените их", true);
            return;
        }
        if (_snapshot.Items.Count == 0)
        {
            ShowToast("История уже пустая");
            return;
        }
        ShowConfirm("Очистить историю?",
            "Удалить все записи и принятые материалы из папки хранения LocalDrop? Оригиналы, отправленные с ПК, останутся на месте.",
            "Очистить", () =>
            {
                var result = _host.ClearHistory();
                ShowToast(result.Message, !result.Ok);
                RefreshUi();
            });
    }

    private void ShowConfirm(string title, string message, string confirmLabel, Action onConfirm)
    {
        _confirmAction = onConfirm;
        ConfirmTitle.Text = title;
        ConfirmMessage.Text = message;
        ConfirmOkButton.Content = confirmLabel;
        ConfirmOkButton.Style = Sty("BtnDanger");
        KeyboardNavigation.SetTabNavigation(ConfirmCard, KeyboardNavigationMode.Cycle);
        ConfirmOverlay.Visibility = Visibility.Visible;
        ConfirmCancelButton.Focus();
    }

    private void CloseConfirm()
    {
        _confirmAction = null;
        ConfirmOverlay.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------------
    // Devices
    // ---------------------------------------------------------------------

    private void RebuildDevices(IReadOnlyList<DeviceInfo> devices)
    {
        DevicesList.Children.Clear();
        DevicesEmpty.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var device in devices)
        {
            DevicesList.Children.Add(BuildDeviceCard(device));
        }
    }

    private Border BuildDeviceCard(DeviceInfo device)
    {
        var card = new Border
        {
            Background = Br("SurfaceBrush"),
            BorderBrush = Br("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 12, 10, 12),
            Margin = new Thickness(0, 0, 0, 10)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconTile = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(11),
            Background = Br("Surface2Brush"),
            BorderBrush = Br("LineBrush"),
            BorderThickness = new Thickness(1)
        };
        iconTile.Child = new IconView
        {
            Data = IconGeometries.Smartphone,
            Width = 19,
            Height = 19,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Br("Text2Brush")
        };
        grid.Children.Add(iconTile);

        var info = new StackPanel { Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(info, 1);
        info.Children.Add(new TextBlock
        {
            Text = device.Name,
            FontSize = 15,
            FontWeight = FontWeights.Medium,
            Foreground = Br("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = device.Name
        });
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        statusRow.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = Br(device.Online ? "OkBrush" : "Text3Brush"),
            VerticalAlignment = VerticalAlignment.Center
        });
        statusRow.Children.Add(new TextBlock
        {
            Text = UiFormat.DeviceStatus(device),
            Style = Sty("Meta"),
            FontSize = 10.5,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        info.Children.Add(statusRow);
        grid.Children.Add(info);

        var revoke = new Button
        {
            Style = Sty("RowActionDanger"),
            Content = "Отключить",
            MinHeight = 30,
            Padding = new Thickness(7, 0, 7, 0),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        revoke.Click += (_, _) => RequestRevokeDevice(device);
        Grid.SetColumn(revoke, 2);
        grid.Children.Add(revoke);

        card.Child = grid;
        return card;
    }

    private void RequestRevokeDevice(DeviceInfo device)
    {
        ShowConfirm("Отключить устройство?",
            $"«{device.Name}» больше не сможет передавать файлы, пока не отсканирует новый QR-код. История останется на месте.",
            "Отключить", () =>
            {
                var ok = _host.RevokeDevice(device.Id);
                ShowToast(ok ? "Устройство отключено" : "Устройство уже отключено", !ok);
                RefreshUi();
            });
    }

    // ---------------------------------------------------------------------
    // Settings and pairing
    // ---------------------------------------------------------------------

    private void UpdateSettings(AppSnapshot s)
    {
        StoragePathText.Text = s.StorageFolder;
        ServerStatusText.Text = s.ServerRunning ? "Сервер работает" : "Сервер остановлен";
        ServerStatusDot.Fill = Br(s.ServerRunning ? "OkBrush" : "DangerBrush");
        ServerPortText.Text = s.Port > 0 ? "порт " + s.Port : "";
        var selected = s.Addresses.FirstOrDefault(a => a.Address == s.SelectedAddress);
        ServerAddressText.Text = selected is null ? "Локальная сеть не найдена" : $"http://{selected.Address}:{s.Port}";
        UpdateFeatureSettings(s);
    }

    private void UpdatePairingUi(AppSnapshot s)
    {
        if (s.Pairing is not { } p) return;
        var selectedLabel = s.Addresses.FirstOrDefault(a => a.Address == s.SelectedAddress)?.Label ?? "";
        var signature = p.Code + "|" + p.Url + "|" + p.ExpiresAt.UtcTicks + "|" + s.Addresses.Count + "|" + selectedLabel;
        if (signature != _pairingUiSignature)
        {
            _pairingUiSignature = signature;
            try
            {
                var qr = MakeQrBitmap(p.Url);
                HeroQrImage.Source = qr;
                OverlayQrImage.Source = qr;
                HeroQrImage.Width = qr.PixelWidth;
                HeroQrImage.Height = qr.PixelHeight;
                OverlayQrImage.Width = qr.PixelWidth;
                OverlayQrImage.Height = qr.PixelHeight;
                HeroPairUrlText.Text = p.Url;
                OverlayPairUrl.Text = p.Url;
            }
            catch (Exception ex)
            {
                AppLog.Error("QR generation failed", ex);
            }
        }
        UpdatePairingCountdown(p);

        var multiple = s.Addresses.Count > 1;
        var networkText = multiple ? "Сеть: " + selectedLabel : "";
        HeroNetworkButton.Content = networkText;
        HeroNetworkButton.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        OverlayNetworkButton.Content = networkText;
        OverlayNetworkButton.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        ChangeNetworkButton.Visibility = multiple ? Visibility.Visible : Visibility.Collapsed;
        HeroLanWarning.Visibility = p.HasLan ? Visibility.Collapsed : Visibility.Visible;
        OverlayLanWarning.Visibility = p.HasLan ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdatePairingCountdown(PairingInfo pairing)
    {
        var remaining = pairing.ExpiresAt - DateTimeOffset.UtcNow;
        string text;
        if (remaining <= TimeSpan.Zero)
        {
            text = "Обновляю код…";
        }
        else
        {
            var total = (int)Math.Ceiling(remaining.TotalSeconds);
            text = $"Код действует ещё {total / 60}:{total % 60:00}";
        }
        HeroPairCountdown.Text = text;
        OverlayPairCountdown.Text = text;
    }

    private static BitmapImage LoadBitmap(byte[] png)
    {
        var bitmap = new BitmapImage();
        using var stream = new MemoryStream(png);
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapImage MakeQrBitmap(string url)
    {
        using var data = QRCodeGenerator.GenerateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var dark = new byte[] { 0x17, 0x13, 0x0D, 0xFF };
        var light = new byte[] { 0xF4, 0xEF, 0xE6, 0xFF };
        var scale = 7;
        BitmapImage bitmap;
        while (true)
        {
            var png = new PngByteQRCode(data).GetGraphic(scale, dark, light, drawQuietZones: true);
            bitmap = LoadBitmap(png);
            if (bitmap.PixelWidth <= QrTargetPixels || scale <= 2) break;
            scale--;
        }
        return bitmap;
    }

    private void OpenPairingOverlay()
    {
        _host.GetPairingInfo(forceNew: true);
        RefreshUi();
        PairingOverlay.Visibility = Visibility.Visible;
        KeyboardNavigation.SetTabNavigation(PairingCard, KeyboardNavigationMode.Cycle);
        PairingCloseButton.Focus();
    }

    private void ClosePairingOverlay(bool silent = false)
    {
        if (PairingOverlay.Visibility != Visibility.Visible) return;
        PairingOverlay.Visibility = Visibility.Collapsed;
        if (silent) return;
        if (_currentView == "devices") AddDeviceButton.Focus();
        else if (_currentView == "transfer") NavTransfer.Focus();
        else NavHistory.Focus();
    }

    private void CopyPairLink()
    {
        var pair = _snapshot?.Pairing ?? _host.GetPairingInfo(false);
        try
        {
            Clipboard.SetText(pair.Url);
            ShowToast("Ссылка скопирована");
        }
        catch (Exception ex)
        {
            AppLog.Error("Clipboard copy failed", ex);
            ShowToast("Не удалось скопировать ссылку", true);
        }
    }

    private void OpenStorageFolder()
    {
        try
        {
            Directory.CreateDirectory(_host.StorageFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_host.StorageFolder}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Open storage folder failed", ex);
            ShowToast("Не удалось открыть папку хранения", true);
        }
    }

    // ---------------------------------------------------------------------
    // Views / nav
    // ---------------------------------------------------------------------

    private void ShowView(string view)
    {
        if (view == "settings")
        {
            if (_currentView != "settings") _lastTabView = _currentView;
        }
        else if (view is "transfer" or "history" or "devices")
        {
            _lastTabView = view;
        }
        _currentView = view;

        TransferView.Visibility = view == "transfer" ? Visibility.Visible : Visibility.Collapsed;
        HistoryView.Visibility = view == "history" ? Visibility.Visible : Visibility.Collapsed;
        DevicesView.Visibility = view == "devices" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view == "settings" ? Visibility.Visible : Visibility.Collapsed;

        NavTransfer.IsChecked = view == "transfer";
        NavHistory.IsChecked = view == "history";
        NavDevices.IsChecked = view == "devices";

        if (view == "settings")
        {
            SettingsButton.SetValue(Control.ForegroundProperty, Br("AccentBrush"));
            SettingsButton.ToolTip = "Закрыть настройки";
        }
        else
        {
            SettingsButton.ClearValue(Control.ForegroundProperty);
            SettingsButton.ToolTip = "Настройки";
        }
    }

    // ---------------------------------------------------------------------
    // Composer: text and files
    // ---------------------------------------------------------------------

    private void UpdateComposerState()
    {
        var pending = _pendingLargeText is not null || _pendingLargeFilePath is not null;
        LargeTextPanel.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        ComposerInputArea.Visibility = pending ? Visibility.Collapsed : Visibility.Visible;
        if (pending)
        {
            LargeTextName.Text = _pendingLargeTitle ?? "Большой текст";
            var source = _pendingLargeFilePath is not null ? "Текст из файла" : "Вставленный текст";
            LargeTextMeta.Text = source + " · " + UiFormat.Bytes(_pendingLargeSize);
        }
        var empty = TextComposer.Text.Length == 0;
        TextPlaceholder.Visibility = !pending && empty ? Visibility.Visible : Visibility.Collapsed;
        TextCharCount.Text = pending ? "" : (empty ? "0 символов" : $"{TextComposer.Text.Length.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))} {UiFormat.Plural(TextComposer.Text.Length, "символ", "символа", "символов")}");
        SendTextButton.IsEnabled = !_textSendBusy && (pending || !empty);
        ChooseTextFileButton.IsEnabled = !_textSendBusy;
        ClearLargeTextButton.IsEnabled = !_textSendBusy;
        if (TextComposer.IsEnabled == _textSendBusy) TextComposer.IsEnabled = !_textSendBusy;
    }

    private void ClearPendingLargeText()
    {
        _pendingLargeText = null;
        _pendingLargeFilePath = null;
        _pendingLargeTitle = null;
        _pendingLargeSize = 0;
    }

    private void SetLargeClipboardText(string text, string? typedPrefix)
    {
        var combined = string.IsNullOrEmpty(typedPrefix) ? text : typedPrefix + "\n" + text;
        ClearPendingLargeText();
        _pendingLargeText = combined;
        _pendingLargeTitle = "Большой текст";
        _pendingLargeSize = Encoding.UTF8.GetByteCount(combined);
        TextComposer.Text = "";
        UpdateComposerState();
    }

    private void SetLargeFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            ClearPendingLargeText();
            _pendingLargeFilePath = path;
            _pendingLargeTitle = string.IsNullOrWhiteSpace(Path.GetFileNameWithoutExtension(path)) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            _pendingLargeSize = info.Length;
            TextComposer.Text = "";
            UpdateComposerState();
            ShowToast("Текст из файла готов к отправке");
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not inspect text file", ex);
            ShowToast("Не удалось прочитать файл", true);
        }
    }

    private async Task SendTextAsync()
    {
        if (_textSendBusy) return;
        var deviceId = _targetDeviceId;
        if (string.IsNullOrEmpty(deviceId))
        {
            ShowToast("Сначала подключите устройство", true);
            return;
        }

        var pending = _pendingLargeText is not null || _pendingLargeFilePath is not null;
        if (!pending && TextComposer.Text.Length == 0) return;

        _textSendBusy = true;
        UpdateComposerState();
        try
        {
            (bool Ok, string Message) result;
            if (_pendingLargeFilePath is not null)
            {
                result = await _host.SendTextFromFileAsync(_pendingLargeFilePath, deviceId);
            }
            else if (_pendingLargeText is not null)
            {
                result = await _host.SendTextAsync(_pendingLargeText, _pendingLargeTitle ?? "Большой текст", deviceId);
            }
            else
            {
                var text = TextComposer.Text;
                result = await _host.SendTextAsync(text, null, deviceId);
                if (result.Ok && TextComposer.Text == text)
                {
                    TextComposer.Text = "";
                }
            }
            if (result.Ok && pending) ClearPendingLargeText();
            ShowToast(result.Message, !result.Ok);
        }
        catch (Exception ex)
        {
            AppLog.Error("Send text UI failed", ex);
            ShowErrorDialog(
                "Не удалось отправить текст",
                "Текст не ушёл на компьютер. Проверь, что телефон в той же Wi‑Fi, и попробуй ещё раз.",
                BuildDiagnostic("LD-TEXT-01", ex.Message));
        }
        finally
        {
            _textSendBusy = false;
            UpdateComposerState();
            if (!_exitRequested) RefreshUi();
            if (_currentView == "transfer" && !pending) TextComposer.Focus();
        }
    }

    private async void SendPaths(IEnumerable<string> paths)
    {
        if (_snapshot is null) return;
        var id = _targetDeviceId;
        if (string.IsNullOrEmpty(id))
        {
            ShowToast("Сначала подключите устройство", true);
            return;
        }
        var list = paths.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        if (list.Count == 0) return;
        var files = list.Where(File.Exists).ToList();
        var folders = list.Where(Directory.Exists).ToList();
        if (files.Count == 0 && folders.Count == 0)
        {
            ShowToast("Файлы или папки не найдены", true);
            return;
        }
        try
        {
            if (files.Count > 0)
            {
                var result = _host.SendFiles(files, id);
                ShowToast(result.Message, !result.Ok);
                RefreshUi();
            }
            foreach (var folder in folders)
            {
                var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
                if (string.IsNullOrEmpty(folderName)) folderName = folder;
                ShowToast($"Паковываю папку «{folderName}» в ZIP…");
                var folderResult = await _host.SendFolderAsync(folder, id);
                ShowToast(folderResult.Message, !folderResult.Ok);
                RefreshUi();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Send files UI failed", ex);
            ShowErrorDialog(
                "Не удалось отправить файлы",
                "Не получилось поставить файлы в очередь. Проверь, что они ещё доступны, и попробуй снова.",
                BuildDiagnostic("LD-FILE-SEND", ex.Message));
        }
    }

    private void SetDropHighlight(bool highlight)
    {
        DropZone.Background = Br(highlight ? "Surface3Brush" : "SurfaceBrush");
        DropZone.BorderBrush = Br(highlight ? "AccentBrush" : "LineStrongBrush");
    }

    private void DropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            SetDropHighlight(true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void DropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            SetDropHighlight(true);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void DropZone_DragLeave(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
    }

    private void DropZone_Drop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        e.Handled = true;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            SendPaths(paths);
        }
    }

    // ---------------------------------------------------------------------
    // XAML event handlers
    // ---------------------------------------------------------------------

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentView == "settings") ShowView(_lastTabView);
        else ShowView("settings");
    }

    private void NavTransfer_Click(object sender, RoutedEventArgs e) => ShowView("transfer");
    private void NavHistory_Click(object sender, RoutedEventArgs e) => ShowView("history");
    private void NavDevices_Click(object sender, RoutedEventArgs e) => ShowView("devices");
    private void RecentAllButton_Click(object sender, RoutedEventArgs e) => ShowView("history");

    private void CopyPairLink_Click(object sender, RoutedEventArgs e) => CopyPairLink();

    private void NewPairCode_Click(object sender, RoutedEventArgs e)
    {
        _host.GetPairingInfo(forceNew: true);
        RefreshUi();
    }

    private void ChangeNetwork_Click(object sender, RoutedEventArgs e)
    {
        _host.CycleAddress();
        RefreshUi();
        var s = _snapshot;
        if (s is not null)
        {
            var selected = s.Addresses.FirstOrDefault(a => a.Address == s.SelectedAddress);
            if (selected is not null) ShowToast("Сеть: " + selected.Label);
        }
    }

    private void OpenPairingOverlay_Click(object sender, RoutedEventArgs e) => OpenPairingOverlay();

    private void ClosePairingOverlay_Click(object sender, RoutedEventArgs e) => ClosePairingOverlay();

    private void PairingOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!PairingCard.IsMouseOver) ClosePairingOverlay();
    }

    private void ConfirmOverlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!ConfirmCard.IsMouseOver) CloseConfirm();
    }

    private void ConfirmCancelButton_Click(object sender, RoutedEventArgs e) => CloseConfirm();

    private void ConfirmOkButton_Click(object sender, RoutedEventArgs e)
    {
        var action = _confirmAction;
        _confirmAction = null;
        ConfirmOverlay.Visibility = Visibility.Collapsed;
        action?.Invoke();
    }

    private void ClearHistoryButton_Click(object sender, RoutedEventArgs e) => RequestClearHistory();

    private void ChooseFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите файлы для отправки",
            Filter = "Все файлы (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            SendPaths(dialog.FileNames);
        }
    }

    private void ChooseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для отправки",
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            SendPaths(new[] { dialog.FolderName });
        }
    }

    private void TextComposer_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateComposerState();
    }

    private void TextComposer_Pasting(object sender, DataObjectPastingEventArgs e)
    {
        try
        {
            string? text = null;
            if (e.DataObject.GetDataPresent(DataFormats.UnicodeText))
            {
                text = e.DataObject.GetData(DataFormats.UnicodeText) as string;
            }
            else if (e.DataObject.GetDataPresent(DataFormats.Text))
            {
                text = e.DataObject.GetData(DataFormats.Text) as string;
            }
            if (text is null || text.Length <= LargePasteThreshold) return;
            e.CancelCommand();
            var prefix = TextComposer.Text;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                SetLargeClipboardText(text, prefix);
                ShowToast("Большой текст готов к отправке");
            }), DispatcherPriority.Input);
        }
        catch (Exception ex)
        {
            AppLog.Error("Large paste interception failed", ex);
        }
    }

    private void TextComposer_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            _ = SendTextAsync();
        }
    }

    private void ClearLargeTextButton_Click(object sender, RoutedEventArgs e)
    {
        if (_textSendBusy) return;
        ClearPendingLargeText();
        UpdateComposerState();
        TextComposer.Focus();
    }

    private void ChooseTextFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_textSendBusy) return;
        var dialog = new OpenFileDialog
        {
            Title = "Выберите текстовый файл",
            Filter = "Текст и код|*.txt;*.md;*.log;*.json;*.csv;*.xml;*.yaml;*.yml;*.cs;*.js;*.ts;*.py;*.html;*.css|Все файлы (*.*)|*.*",
            Multiselect = false,
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == true)
        {
            SetLargeFile(dialog.FileName);
        }
    }

    private void SendTextButton_Click(object sender, RoutedEventArgs e)
    {
        _ = SendTextAsync();
    }

    private void OpenStorageButton_Click(object sender, RoutedEventArgs e) => OpenStorageFolder();

    private void ChangeStorageButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Выберите папку для принятых файлов",
            InitialDirectory = _host.StorageFolder,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        var result = _host.SetStorageFolder(dialog.FolderName);
        ShowToast(result.Message, !result.Ok);
        RefreshUi();
    }
}
