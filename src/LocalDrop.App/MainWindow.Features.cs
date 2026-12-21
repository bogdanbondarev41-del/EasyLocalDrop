using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using LocalDrop.Core;
using Microsoft.Win32;

namespace LocalDrop.App;

public partial class MainWindow
{
    private static readonly Dictionary<string, string> DarkPalette = new(StringComparer.Ordinal)
    {
        ["BgBrush"] = "#0B0A09", ["SurfaceBrush"] = "#141311", ["Surface2Brush"] = "#1A1815",
        ["Surface3Brush"] = "#25211C", ["Surface4Brush"] = "#2D2822",
        ["LineBrush"] = "#17F4EFE6", ["LineStrongBrush"] = "#29F4EFE6",
        ["TextBrush"] = "#F4EFE6", ["Text2Brush"] = "#B9B1A4", ["Text3Brush"] = "#90887C",
        ["InkBrush"] = "#17130D", ["AccentBrush"] = "#F2A44A", ["AccentSoftBrush"] = "#24F2A44A",
        ["OkBrush"] = "#77C99A", ["DangerBrush"] = "#EF7B6D", ["DangerSoftBrush"] = "#24EF7B6D",
        ["PaperBrush"] = "#F4EFE6", ["PaperInkBrush"] = "#17130D", ["ScrimBrush"] = "#CC000000",
        ["ToastBrush"] = "#26221C", ["OnDangerBrush"] = "#1A0D0B",
        ["BtnPrimaryHoverBrush"] = "#FFFAF0", ["BtnPrimaryPressedBrush"] = "#E6DFD2",
        ["DangerHoverBrush"] = "#F28F82", ["DangerPressedBrush"] = "#D96A5D"
    };

    private static readonly Dictionary<string, string> LightPalette = new(StringComparer.Ordinal)
    {
        ["BgBrush"] = "#F6F1E8", ["SurfaceBrush"] = "#FFFDF8", ["Surface2Brush"] = "#F0E9DE",
        ["Surface3Brush"] = "#E5DBCB", ["Surface4Brush"] = "#D8CCBA",
        ["LineBrush"] = "#1F17130D", ["LineStrongBrush"] = "#3317130D",
        ["TextBrush"] = "#1C1711", ["Text2Brush"] = "#5B5145", ["Text3Brush"] = "#756B60",
        ["InkBrush"] = "#FFFFFF", ["AccentBrush"] = "#B7620B", ["AccentSoftBrush"] = "#22B7620B",
        ["OkBrush"] = "#2F7D57", ["DangerBrush"] = "#B43B2E", ["DangerSoftBrush"] = "#1FB43B2E",
        ["PaperBrush"] = "#FFFDF8", ["PaperInkBrush"] = "#1C1711", ["ScrimBrush"] = "#99000000",
        ["ToastBrush"] = "#FFFDF8", ["OnDangerBrush"] = "#FFFFFF",
        ["BtnPrimaryHoverBrush"] = "#2A241D", ["BtnPrimaryPressedBrush"] = "#120E09",
        ["DangerHoverBrush"] = "#C54B3D", ["DangerPressedBrush"] = "#973025"
    };

    private void UpdateFeatureSettings(AppSnapshot s)
    {
        _updatingSettings = true;
        try
        {
            ConfirmPairingCheckBox.IsChecked = s.ConfirmPairing;
            CopyIncomingTextCheckBox.IsChecked = s.CopyIncomingText;
            var mode = s.ThemeMode is "light" or "system" ? s.ThemeMode : "dark";
            ThemeDarkRadio.IsChecked = mode == "dark";
            ThemeLightRadio.IsChecked = mode == "light";
            ThemeSystemRadio.IsChecked = mode == "system";
            ApplyTheme(mode);
        }
        finally
        {
            _updatingSettings = false;
        }
    }

    private void SettingsToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingSettings || !_isLoaded) return;
        _host.SetConfirmPairing(ConfirmPairingCheckBox.IsChecked == true);
        _host.SetCopyIncomingText(CopyIncomingTextCheckBox.IsChecked == true);
        ShowToast("Настройки сохранены");
        RefreshUi();
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingSettings || !_isLoaded) return;
        if (sender is RadioButton { Tag: string mode } radio && radio.IsChecked == true)
        {
            _host.SetThemeMode(mode);
            ApplyTheme(mode, force: true);
            ShowToast(mode switch
            {
                "light" => "Тема: светлая",
                "system" => "Тема: как в системе",
                _ => "Тема: тёмная"
            });
            RefreshUi();
        }
    }

    private static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value != 0;
        }
        catch
        {
            return false;
        }
    }

    private bool ApplyTheme(string mode, bool force = false)
    {
        if (!_isLoaded && !force) return false;
        if (mode is not ("light" or "system")) mode = "dark";
        var dark = mode == "dark" || (mode == "system" && !IsSystemLightTheme());
        var key = (dark ? "dark" : "light") + ":" + mode;
        if (!force && key == _lastAppliedThemeKey) return false;
        _lastAppliedThemeKey = key;
        var palette = dark ? DarkPalette : LightPalette;
        foreach (var pair in palette) SetBrushColor(pair.Key, pair.Value);
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                var enabled = dark ? 1 : 0;
                if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
                }
            }
        }
        catch
        {
            // The window still works if the title bar cannot be recolored.
        }
        // Cards, chips and device rows are built in code and capture brush instances.
        // Reset the signatures so the next RefreshUi pass rebuilds them from the new palette.
        _targetsSignature = "";
        _devicesSignature = "";
        _itemsSignature = "";
        if (_currentView == "settings") SettingsButton.SetValue(Control.ForegroundProperty, Br("AccentBrush"));
        if (_isLoaded)
        {
            if (_refreshingUi) _themeChangedDuringRefresh = true;
            else RefreshUi();
        }
        return true;
    }

    private void SetBrushColor(string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        // Brushes loaded from a ResourceDictionary are frozen by WPF, so changing
        // brush.Color silently did nothing before. All XAML brush references are
        // DynamicResource now, so replacing the resource updates the live UI.
        Application.Current.Resources[key] = new SolidColorBrush(color);
        Resources[key] = new SolidColorBrush(color);
    }

    private void Host_IncomingText(string title, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_exitRequested || !_host.CopyIncomingTextEnabled) return;
            if (TrySetClipboardText(text))
            {
                AppLog.Info("Incoming text copied to clipboard");
                if (WindowIsVisibleNow) ShowToast("Текст с телефона скопирован в буфер обмена");
                if (!IsActive || !WindowIsVisibleNow)
                {
                    ShowTrayBalloon("Текст с телефона скопирован в буфер", TextPreviewForNotice(text));
                    FlashTaskbar();
                }
            }
            else
            {
                AppLog.Error("Incoming clipboard copy failed: clipboard busy");
                if (WindowIsVisibleNow) ShowToast("Не удалось скопировать текст в буфер — попробуй ещё раз", true);
                ShowTrayBalloon("EasyLocalDrop", "Не удалось скопировать текст в буфер — открой окно и скопируй вручную");
                FlashTaskbar();
            }
        }), System.Windows.Threading.DispatcherPriority.Send);
    }

    private static string TextPreviewForNotice(string text)
    {
        var single = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)).Trim();
        if (single.Length == 0) return "В буфере обмена";
        return single.Length > 130 ? single[..130] + "…" : single;
    }

    private static bool TrySetClipboardText(string text)
    {
        for (var i = 0; i < 25; i++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (COMException)
            {
                System.Threading.Thread.Sleep(40);
            }
            catch
            {
                return false;
            }
        }
        return false;
    }

    private string BuildDiagnostic(string code, string message)
    {
        var snapshot = _snapshot ?? _host.GetSnapshot();
        var address = snapshot.Addresses.FirstOrDefault(a => a.Address == snapshot.SelectedAddress)?.Address
                      ?? snapshot.Addresses.FirstOrDefault()?.Address ?? "неизвестен";
        var text = new StringBuilder();
        text.AppendLine("EasyLocalDrop diagnostics");
        text.AppendLine("Версия: " + LocalDropHost.Version);
        text.AppendLine("Код ошибки: " + code);
        text.AppendLine("Время: " + DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        text.AppendLine("ПК: " + _host.PcName + " · " + address + ":" + _host.Port);
        text.AppendLine("Сообщение: " + message);
        text.AppendLine("ОС: " + Environment.OSVersion.VersionString);
        return text.ToString().TrimEnd();
    }

    private void ShowErrorDialog(string title, string message, string diagnostics)
    {
        try
        {
            var dialog = new ErrorDialog(title, message, diagnostics);
            if (IsVisible) dialog.Owner = this;
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            AppLog.Error("Error dialog failed", ex);
            ShowToast(message, true);
        }
    }

    private void UpdatePairingRequestUi(AppSnapshot snapshot)
    {
        var pending = snapshot.PendingPairRequests?.FirstOrDefault();
        if (pending is null)
        {
            if (PairRequestOverlay.Visibility == Visibility.Visible)
            {
                PairRequestOverlay.Visibility = Visibility.Collapsed;
                _shownPairRequestId = null;
            }
            return;
        }
        if (PairRequestOverlay.Visibility == Visibility.Visible && _shownPairRequestId == pending.Id) return;
        _shownPairRequestId = pending.Id;
        PairRequestDeviceName.Text = pending.DeviceName;
        PairRequestDetails.Text = $"IP: {pending.IpAddress} · запрос в {pending.CreatedAt.ToLocalTime():HH:mm} · действует до {pending.ExpiresAt.ToLocalTime():HH:mm}";
        PairRequestOverlay.Visibility = Visibility.Visible;
        PairRequestApproveButton.Focus();
        if (!IsVisible || WindowState == WindowState.Minimized) ShowFromTray();
        try
        {
            _tray?.ShowBalloonTip(3500, "EasyLocalDrop",
                "Новое устройство просит доступ. Открой окно, чтобы подтвердить или отклонить.",
                System.Windows.Forms.ToolTipIcon.None);
        }
        catch
        {
            // Balloon hints are optional.
        }
    }

    private void PairRequestOverlay_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Confirmation must be explicit: clicking outside does not approve or reject.
    }

    private void PairRequestApprove_Click(object sender, RoutedEventArgs e)
    {
        var id = _shownPairRequestId;
        if (!string.IsNullOrEmpty(id) && _host.ApprovePairingRequest(id))
        {
            ShowToast("Устройство подключено");
        }
        _shownPairRequestId = null;
        PairRequestOverlay.Visibility = Visibility.Collapsed;
        RefreshUi();
    }

    private void PairRequestReject_Click(object sender, RoutedEventArgs e)
    {
        var id = _shownPairRequestId;
        if (!string.IsNullOrEmpty(id) && _host.RejectPairingRequest(id))
        {
            ShowToast("Запрос на подключение отклонён");
        }
        _shownPairRequestId = null;
        PairRequestOverlay.Visibility = Visibility.Collapsed;
        RefreshUi();
    }
}
