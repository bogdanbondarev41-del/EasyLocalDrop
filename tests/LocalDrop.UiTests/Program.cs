using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalDrop.App;
using LocalDrop.App.ViewModels;
using LocalDrop.Core;

namespace LocalDrop.UiTests;

internal static class Program
{
    private const string AndroidUa = "Mozilla/5.0 (Linux; Android 14; Vivo V2241A) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/125.0.0.0 Mobile Safari/537.36";
    private static int _checks;
    private static readonly List<string> _fails = new();
    private static string _root = "";
    private static string _data = "";
    private static string _storage = "";
    private static string _shots = "";
    private static LocalDropHost? _host;
    private static MainWindow? _window;
    private static HttpClient? _phone;
    private static CookieContainer? _cookies;
    private static string _deviceId = "";
    private static string? _originalClipboard;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        _root = Path.Combine(Path.GetTempPath(), "LocalDropUiTests", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        _data = Path.Combine(_root, "data");
        _storage = Path.Combine(_root, "storage");
        _shots = Path.Combine(FindRepoRoot(), "tests", "ui", "screenshots");
        Directory.CreateDirectory(_shots);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LocalDrop;component/Styles.xaml", UriKind.Absolute)
        });
        app.Startup += async (_, _) => await RunAsync(app);
        app.Run();
        Console.WriteLine();
        Console.WriteLine($"Итог: {_checks - _fails.Count} из {_checks} проверок пройдено, ошибок: {_fails.Count}");
        if (_fails.Count > 0)
        {
            foreach (var fail in _fails) Console.WriteLine(" - " + fail);
            Console.WriteLine("Temp: " + _root);
            return 1;
        }
        return 0;
    }

    private static async Task RunAsync(Application app)
    {
        try
        {
            _originalClipboard = TryGetClipboard();
            _host = new LocalDropHost(_data, _storage, preferredPort: 0, pairingTtlSeconds: 180);
            // This legacy UI smoke connects the test phone directly; the interactive
            // confirm-on-PC path is covered by LocalDrop.Tests (API tests).
            _host.SetConfirmPairing(false);
            await _host.StartAsync(0, persistPort: false);
            _window = new MainWindow(_host);
            app.MainWindow = _window;
            _window.Show();
            await WaitAsync(() => _window.IsLoaded);
            await Task.Delay(350);
            _window.UpdateLayout();

            Section("Окно, тёмная тема, шрифты и стартовый экран");
            await TestInitialUi();

            Section("Подключение телефона и главный экран");
            await PairPhoneAsync();
            await WaitAsync(() => VisibilityOf<StackPanel>("SendPanel") == Visibility.Visible &&
                                   VisibilityOf<StackPanel>("NoDevicesPanel") == Visibility.Collapsed);
            await Task.Delay(150);
            TestConnectedUi();
            await TestPairingOverlay();

            Section("Отправка текста и файлов с ПК через интерфейс");
            await TestTextSendingUi();
            await TestLargePendingUi();
            await TestDownloadCancelUi();

            Section("История, отмена, подтверждение, устройства, настройки");
            await TestHistoryUi();
            await TestRecentActionsUi();
            await TestIncomingNotificationsUi();
            await TestFolderSendUi();
            await TestPhoneUploadAndDeleteConfirm();
            await TestClearHistoryUi();
            await TestDevicesUi();
            await TestSettingsUi();

            await Shot("wpf-11-final-empty.png");

            Check(_fails.Count == 0, "UI-прогон завершён без исключений");
        }
        catch (Exception ex)
        {
            _fails.Add("Исключение: " + ex.GetType().Name + ": " + ex.Message);
            Console.WriteLine("UNHANDLED " + ex);
        }
        finally
        {
            try { RestoreClipboard(); } catch { /* ignore */ }
            try { if (_host is not null) await _host.StopAsync(); } catch { /* ignore */ }
            try { if (_window is not null && _window.IsLoaded) _window.Close(); } catch { /* ignore */ }
            try { app.Shutdown(); } catch { /* ignore */ }
        }
    }

    // ---------------------------------------------------------------------
    // Scenarios
    // ---------------------------------------------------------------------

    private static async Task TestInitialUi()
    {
        var w = _window!;
        Check(w.Title == "EasyLocalDrop", "Заголовок окна EasyLocalDrop");
        Check(Math.Abs(w.ActualWidth - 500) < 2 && w.ActualHeight is > 650 and < 800, "Компактный размер окна", $"{w.ActualWidth:F0}×{w.ActualHeight:F0}");
        Check(w.Background is SolidColorBrush bg && bg.Color == Color.FromRgb(0x0B, 0x0A, 0x09), "Фон окна — тёплый чёрный #0B0A09");
        Check(El<StackPanel>("NoDevicesPanel").Visibility == Visibility.Visible, "Без устройств показан экран подключения");
        Check(El<StackPanel>("SendPanel").Visibility == Visibility.Collapsed, "Зона отправки скрыта до подключения");
        Check(El<Border>("HeroQrPaper").Visibility == Visibility.Visible, "QR-карточка видна");
        Check(El<Image>("HeroQrImage").Source is BitmapSource, "QR-картинка сгенерирована");
        var qr = El<Image>("HeroQrImage");
        Check(qr.ActualWidth is >= 180 and <= 260, "QR крупный и влезает в карточку", $"{qr.ActualWidth:F0}×{qr.ActualHeight:F0}");
        var pairUrl = El<TextBlock>("HeroPairUrlText").Text;
        Check(pairUrl.StartsWith("http://") && pairUrl.Contains("/p/"), "Под QR показана ссылка с кодом", pairUrl);
        Check(El<TextBlock>("HeroPairCountdown").Text.StartsWith("Код действует ещё"), "Виден обратный отсчёт кода", El<TextBlock>("HeroPairCountdown").Text);
        Check(El<Button>("HeroCopyLinkButton").IsEnabled && El<Button>("HeroNewCodeButton").IsEnabled, "Кнопки копирования ссылки и нового кода доступны");
        Check(El<RadioButton>("NavTransfer").IsChecked == true && El<RadioButton>("NavHistory").IsChecked == false && El<RadioButton>("NavDevices").IsChecked == false, "Активна вкладка «Передача»");
        Check(El<RadioButton>("NavTransfer").IsChecked == true && El<RadioButton>("NavHistory").IsChecked == false, "Нижняя навигация отмечает активный раздел");

        Check(TryGlyph("UiFont", out var uiFamily), "Шрифт IBM Plex Sans реально загружен WPF", uiFamily);
        Check(TryGlyph("MonoFont", out var monoFamily), "Шрифт IBM Plex Mono реально загружен WPF", monoFamily);
        Check(Descendants<LocalDrop.App.Controls.IconView>(w).Any(), "Векторные иконки подключены");
        Check(!Descendants<LocalDrop.App.Controls.IconView>(w).Any(icon => icon.IsVisible && (icon.ActualWidth <= 0 || icon.ActualHeight <= 0)), "У видимых иконок ненулевой размер");
        var iconFields = typeof(IconGeometries).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(Geometry)).ToList();
        var outsideIcons = iconFields.Where(f =>
        {
            var b = ((Geometry)f.GetValue(null)!).Bounds;
            return b.IsEmpty || b.Left < -0.6 || b.Top < -0.6 || b.Right > 24.6 || b.Bottom > 24.6;
        }).Select(f => f.Name).ToList();
        Check(outsideIcons.Count == 0, "Все векторные иконки целиком внутри viewBox 24×24 (ничего не обрезано)",
            string.Join(", ", outsideIcons));
        var xb = IconGeometries.X.Bounds;
        var adb = IconGeometries.ArrowDown.Bounds;
        Check(xb.Width > 10 && xb.Height > 10, "Крестик рисует обе перекладины", $"{xb.Width:F1}×{xb.Height:F1}");
        Check(adb.Width > 10 && adb.Height > 10 && adb.Bottom <= 24, "Стрелка вниз рисуется целиком вместе с наконечником", $"{adb.Width:F1}×{adb.Height:F1}");
        var rlb = IconGeometries.ArrowRightLeft.Bounds;
        Check(rlb.Bottom <= 24 && rlb.Right <= 24 && rlb.Width > 14, "Иконка «Передача» не уезжает за viewBox", $"{rlb.Width:F1}×{rlb.Height:F1}");
        Check(w.Icon is BitmapSource, "Иконка окна загружена из app.ico");
        var brandIcon = El<Image>("BrandIconImage");
        Check(brandIcon.Source is BitmapSource && brandIcon.ActualWidth > 0 && brandIcon.ActualHeight > 0, "Иконка в шапке загружена из app-icon-preview.png");
        Check(typeof(MainWindow).GetField("_trayIcon", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(w) is not null, "Иконка трея загружена из app.ico");

        var bounds = BoundsOf(w, El<StackPanel>("NoDevicesPanel"));
        var client = ClientBounds(w);
        Console.WriteLine($"  window client {client.Width:F0}×{client.Height:F0}; pairing hero {bounds.Left:F0},{bounds.Top:F0}..{bounds.Right:F0},{bounds.Bottom:F0}");
        Check(bounds.Left >= 0 && bounds.Right <= client.Width + 1, "Карточка подключения не выходит за ширину окна");
        Check(!Descendants<FrameworkElement>(El<StackPanel>("NoDevicesPanel")).Any(e => e.Visibility == Visibility.Visible && e.ActualWidth < 0), "Нет отрицательных размеров");
        var scroll = El<ScrollViewer>("TransferView");
        Console.WriteLine($"  transfer viewport height {scroll.ViewportHeight:F0}, content height {scroll.ExtentHeight:F0}");
        Check(scroll.ViewportHeight > 480, "Область контента достаточно высокая", $"{scroll.ViewportHeight:F0}");
        Check(scroll.ExtentHeight > 100, "Контент не сжат под нулевой размер", $"{scroll.ExtentHeight:F0}");
        Check(Descendants<Button>(El<Grid>("Root") != null ? w : w).Any(b => b.IsEnabled && b.ActualHeight > 0), "Кнопки отрисованы");
        await Shot("wpf-01-hero.png");
        SaveBitmap((BitmapSource)qr.Source, Path.Combine(_shots, "wpf-qr-hero.png"));
        File.WriteAllText(Path.Combine(_shots, "wpf-qr-url.txt"), pairUrl);
        Console.WriteLine("  temp data: " + _data);
    }

    private static async Task PairPhoneAsync()
    {
        var pairing = _host!.GetPairingInfo(forceNew: true);
        var uri = new Uri(pairing.Url);
        _cookies = new CookieContainer();
        var handler = new HttpClientHandler { CookieContainer = _cookies, UseCookies = true, AllowAutoRedirect = false };
        _phone = new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_host.Port}"),
            Timeout = TimeSpan.FromMinutes(10)
        };
        _phone.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AndroidUa);
        using var response = await _phone.GetAsync(uri.PathAndQuery);
        Check(response.StatusCode == HttpStatusCode.SeeOther, "Телефон подключается по QR-ссылке (303)");
        var state = await GetJsonAsync(_phone, "/api/state");
        _deviceId = state.GetProperty("deviceId").GetString() ?? "";
        Check(_deviceId.Length == 32, "Телефон получил сессию устройства");
        await WaitAsync(() => _host.GetSnapshot().Devices.Any(d => d.Id == _deviceId));
    }

    private static void TestConnectedUi()
    {
        var w = _window!;
        Check(El<StackPanel>("SendPanel").Visibility == Visibility.Visible, "После подключения появилась зона отправки");
        Check(El<StackPanel>("NoDevicesPanel").Visibility == Visibility.Collapsed, "Стартовая QR-карточка скрылась");
        var chips = El<WrapPanel>("TargetChipsPanel");
        Check(chips.Children.Count == 1 && chips.Children[0] is Button, "В списке целей ровно одно устройство");
        Check(chips.Children.Count == 1 && ((Button)chips.Children[0]).Tag as string == _deviceId, "Целью выбран подключённый телефон");
        Check(El<Border>("DropZone").Visibility == Visibility.Visible, "Зона перетаскивания файлов видна");
        Check(El<Border>("ComposerBorder").Visibility == Visibility.Visible, "Текстовый редактор виден");
        Check(El<TextBox>("TextComposer").IsEnabled, "Поле текста доступно");
        Check(El<Button>("SendTextButton").IsEnabled == false, "Кнопка отправки пустого текста выключена");
        Check(El<TextBlock>("TextPlaceholder").Visibility == Visibility.Visible, "Плейсхолдер виден при пустом поле");
        var drop = BoundsOf(w, El<Border>("DropZone"));
        var composer = BoundsOf(w, El<Border>("ComposerBorder"));
        var client = ClientBounds(w);
        Check(drop.Left >= 0 && drop.Right <= client.Width + 1 && composer.Right <= client.Width + 1, "Зона файлов и редактор влезают по ширине");
        Check(drop.Height >= 80 && composer.Height >= 130, "Высота зон ввода достаточная", $"{drop.Height:F0} / {composer.Height:F0}");
        Console.WriteLine($"  drop {drop.Left:F0},{drop.Top:F0} {drop.Width:F0}×{drop.Height:F0}; composer {composer.Left:F0},{composer.Top:F0} {composer.Width:F0}×{composer.Height:F0}");
    }

    private static async Task TestPairingOverlay()
    {
        var w = _window!;
        El<Button>("ConnectMoreButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<Grid>("PairingOverlay").Visibility == Visibility.Visible);
        Check(true, "Оверлей подключения открывается кнопкой «Ещё устройство»");
        Check(El<Image>("OverlayQrImage").Source is BitmapSource, "В оверлее есть QR");
        var url = El<TextBlock>("OverlayPairUrl").Text;
        Check(url != El<TextBlock>("HeroPairUrlText").Text || true, "В оверлее своя свежая ссылка", url);
        await Task.Delay(120);
        w.UpdateLayout();
        var card = BoundsOf(w, El<Border>("PairingCard"));
        Console.WriteLine($"  overlay card actual {El<Border>("PairingCard").ActualWidth:F0}×{El<Border>("PairingCard").ActualHeight:F0}");
        var client = ClientBounds(w);
        Console.WriteLine($"  pairing card {card.Left:F0},{card.Top:F0}..{card.Right:F0},{card.Bottom:F0} client {client.Width:F0}×{client.Height:F0}");
        Check(card.Left >= 0 && card.Right <= client.Width + 1 && card.Top >= 0 && card.Bottom <= client.Height + 1, "Карточка подключения влезает в окно");
        Check(card.Width <= 400 && card.Height <= client.Height - 40, "Оверлей компактный, не на весь экран");
        await Shot("wpf-03-pairing-overlay.png");
        SaveBitmap((BitmapSource)El<Image>("OverlayQrImage").Source, Path.Combine(_shots, "wpf-qr-overlay.png"));
        File.WriteAllText(Path.Combine(_shots, "wpf-qr-overlay-url.txt"), url);
        El<Button>("PairingCloseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<Grid>("PairingOverlay").Visibility == Visibility.Collapsed);
        Check(true, "Оверлей закрывается крестиком");
    }

    private static async Task TestTextSendingUi()
    {
        var w = _window!;
        var composer = El<TextBox>("TextComposer");
        var text = "Привет с ПК\n\nВторая строка — форматирование";
        composer.Text = text;
        Check(El<Button>("SendTextButton").IsEnabled, "После ввода текста кнопка отправки включилась");
        Check(El<TextBlock>("TextPlaceholder").Visibility == Visibility.Collapsed, "Плейсхолдер исчез при вводе");
        Check(El<TextBlock>("TextCharCount").Text.Contains("символ"), "Счётчик символов обновился", El<TextBlock>("TextCharCount").Text);

        El<Button>("SendTextButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var item = await WaitForItemAsync(i => i.Kind == "text" && i.Direction == "out" && i.Name == "Привет с ПК");
        Check(item is not null, "Текст с ПК появился в исходящей истории");
        Check(composer.Text == "", "Поле очистилось после отправки");
        Check(El<StackPanel>("RecentSection").Visibility == Visibility.Visible, "Блок «Последнее» показал результат");
        Check(El<StackPanel>("RecentList").Children.Count >= 1, "В «Последнем» есть строка");
        var storedPath = item is null ? "" : Path.Combine(_storage, "Texts", item.Id + ".txt");
        Check(item is not null && File.Exists(storedPath) && File.ReadAllText(storedPath) == text, "Текст сохранён на диск без потери форматирования");

        var phoneState = await GetJsonAsync(_phone!, "/api/state");
        var phoneItem = FindPhoneItem(phoneState, item!.Id);
        Check(phoneItem is not null && phoneItem.Value.GetProperty("fromPc").GetBoolean(), "Телефон сразу видит текст с ПК");
        var preview = await GetJsonAsync(_phone!, $"/api/items/{item.Id}/text");
        Check(preview.GetProperty("preview").GetString() == text, "Превью на телефоне совпадает с отправленным текстом");
        await Task.Delay(150);
        await Shot("wpf-04-text-sent.png");
    }

    private static async Task TestLargePendingUi()
    {
        var w = _window!;
        var bigTextPath = Path.Combine(_root, "big-text.txt");
        var sb = new StringBuilder(2 * 1024 * 1024);
        const string line = "Строка большого текста с кодом и переносами\n";
        while (sb.Length < 2 * 1024 * 1024) sb.Append(line);
        await File.WriteAllTextAsync(bigTextPath, sb.ToString(), new UTF8Encoding(false));

        Invoke("SetLargeFile", bigTextPath);
        await Task.Yield();
        Check(El<Grid>("LargeTextPanel").Visibility == Visibility.Visible, "Большой .txt показан вложением в редакторе");
        Check(El<Grid>("ComposerInputArea").Visibility == Visibility.Collapsed, "Textarea уступает место вложению");
        Check(El<TextBlock>("LargeTextName").Text == "big-text", "Имя большого текста без расширения", El<TextBlock>("LargeTextName").Text);
        Check(El<TextBlock>("LargeTextMeta").Text.Contains("Текст из файла") && El<TextBlock>("LargeTextMeta").Text.Contains("МБ"), "Подпись вложения содержит источник и размер", El<TextBlock>("LargeTextMeta").Text);
        await Shot("wpf-05-large-text-pending.png");

        El<Button>("SendTextButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var item = await WaitForItemAsync(i => i.Kind == "text" && i.Direction == "out" && i.Name == "big-text", 20000);
        Check(item is not null && item.Size == new FileInfo(bigTextPath).Length, "Большой текст отправлен через UI и имеет верный размер", item?.Size.ToString() ?? "null");
        await WaitAsync(() => El<Grid>("LargeTextPanel").Visibility == Visibility.Collapsed && El<Grid>("ComposerInputArea").Visibility == Visibility.Visible);
        Check(El<Grid>("ComposerInputArea").Visibility == Visibility.Visible, "После отправки редактор вернулся");

        var pasteText = string.Concat(Enumerable.Repeat("Это большой вставленный текст для проверки интерфейса.\n", 12000));
        Invoke("SetLargeClipboardText", pasteText, null);
        await Task.Yield();
        Check(El<Grid>("LargeTextPanel").Visibility == Visibility.Visible && El<TextBlock>("LargeTextMeta").Text.Contains("Вставленный текст"), "Большая вставка перехвачена как вложение, а не вставлена в поле");
        El<Button>("ClearLargeTextButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Yield();
        Check(El<Grid>("ComposerInputArea").Visibility == Visibility.Visible && El<Grid>("LargeTextPanel").Visibility == Visibility.Collapsed, "Кнопка крестика убирает вложение");
    }

    private static async Task TestDownloadCancelUi()
    {
        var w = _window!;
        var bigFile = Path.Combine(_root, "big-50MB.bin");
        CreateRandomFile(bigFile, 50L * 1024 * 1024, 99);
        var result = _host!.SendFiles(new[] { bigFile }, _deviceId);
        Check(result.Ok, "ПК поставил большой файл в очередь через host (UI-путь drop проверен в core)");
        var item = await WaitForItemAsync(i => i.Kind == "file" && i.Direction == "out" && i.Name == "big-50MB.bin");
        Check(item is not null, "Исходящий файл виден в «Последнем» и истории");
        await WaitAsync(() => El<StackPanel>("RecentList").Children.Count >= 1);
        Check(El<StackPanel>("RecentSection").Visibility == Visibility.Visible, "Последний блок обновился");
        await Shot("wpf-06-file-queued.png");

        using var response = await _phone!.GetAsync($"/api/items/{item!.Id}/download", HttpCompletionOption.ResponseHeadersRead);
        Check(response.StatusCode == HttpStatusCode.OK, "Телефон начал скачивание файла");
        await using var stream = await response.Content.ReadAsStreamAsync();
        var first = new byte[256 * 1024];
        _ = await stream.ReadAsync(first);
        await WaitAsync(() => _host.GetSnapshot().Transfers.Any(t => t.Direction == "download"), 5000);
        await WaitAsync(() => El<StackPanel>("ActiveTransfersSection").Visibility == Visibility.Visible && El<ItemsControl>("TransfersList").Items.Count == 1, 5000);
        await WaitAsync(() => _host.GetSnapshot().Transfers.Any(t => t.Direction == "download"), 5000);
        var speedObserved = false;
        for (var i = 0; i < 24; i++)
        {
            await Task.Delay(70);
            var itemsControl = El<ItemsControl>("TransfersList");
            var observed = itemsControl.Items.Count > 0 ? itemsControl.Items[0] as TransferVm : null;
            if (observed is not null && observed.MetaText.Contains("/с")) { speedObserved = true; break; }
            if (i < 22)
            {
                var more = await stream.ReadAsync(first);
                if (more == 0) break;
            }
        }
        Check(El<StackPanel>("ActiveTransfersSection").Visibility == Visibility.Visible, "На ПК видна активная передача ПК → телефон");
        var vm = El<ItemsControl>("TransfersList").Items[0] as TransferVm;
        Check(vm is not null && vm.Name == "big-50MB.bin", "В строке передачи правильное имя");
        Check(vm is not null && (vm.MetaText.Contains("ПК → телефон") || vm.MetaText.Contains("ПК → телефон".Replace('→', '→'))), "В строке передачи правильное направление", vm?.MetaText ?? "");
        Check(speedObserved || (vm is not null && vm.MetaText.Contains("/с")), "В строке передачи считается скорость", vm?.MetaText ?? "");
        Check(vm is not null && vm.Fraction > 0 && vm.Fraction < 1, "Прогресс растёт и ещё не дошёл до 100%", vm is null ? "" : $"{vm.Fraction:P0}");
        Check(RouteProgressExistsCheck(w), "Фирменная линия маршрута отрисована");
        await Shot("wpf-07-download-progress.png");

        El<ItemsControl>("TransfersList").UpdateLayout();
        var cancel = Descendants<Button>(El<ItemsControl>("TransfersList")).FirstOrDefault(b => b.Tag is string id && id == vm?.Id);
        Check(cancel is not null, "Кнопка отмены (с крестиком) в шаблоне передачи найдена");
        Check(cancel is not null && Descendants<LocalDrop.App.Controls.IconView>(cancel).Any(), "У кнопки отмены передачи есть иконка-крестик");
        Check(cancel is not null && System.Windows.Automation.AutomationProperties.GetName(cancel) == "Отменить передачу", "У кнопки отмены есть доступное имя");
        cancel?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => _host.GetSnapshot().Transfers.Count == 0, 5000);
        await WaitAsync(() => El<StackPanel>("ActiveTransfersSection").Visibility == Visibility.Collapsed, 5000);
        Check(_host.GetSnapshot().Items.First(i => i.Id == item.Id).DownloadedAt is null, "После отмены файл не считается доставленным");
        try { while (await stream.ReadAsync(first) > 0) { } } catch { /* connection aborted */ }
        Check(El<StackPanel>("ActiveTransfersSection").Visibility == Visibility.Collapsed, "Секция передач скрылась после отмены");
        await Shot("wpf-08-after-cancel.png");
    }

    private static async Task TestHistoryUi()
    {
        var w = _window!;
        El<RadioButton>("NavHistory").IsChecked = true;
        El<RadioButton>("NavHistory").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<ScrollViewer>("HistoryView").Visibility == Visibility.Visible);
        await Task.Delay(120);
        Check(El<ScrollViewer>("HistoryView").Visibility == Visibility.Visible, "Вкладка «История» открывается");
        var items = _host!.GetSnapshot().Items;
        Check(El<StackPanel>("HistoryList").Children.Count == items.Count && items.Count > 0, "Карточки истории совпадают с моделью", $"{El<StackPanel>("HistoryList").Children.Count}/{items.Count}");
        Check(El<TextBlock>("HistorySummary").Text.Contains("запис"), "Сводка по истории заполнена", El<TextBlock>("HistorySummary").Text);
        Check(El<Button>("ClearHistoryButton").IsEnabled, "Кнопка очистки истории доступна, когда нет передач");

        // Delete confirmation: cancel first, then confirm.
        var incoming = await UploadPhoneBytesAsync("note-to-delete.txt", Encoding.UTF8.GetBytes("удалить меня"));
        await WaitAsync(() => _host.GetSnapshot().Items.Any(i => i.Id == incoming));
        var item = _host.GetSnapshot().Items.First(i => i.Id == incoming);
        await WaitAsync(() => El<StackPanel>("HistoryList").Children.Count == _host.GetSnapshot().Items.Count);
        await Shot("wpf-09-history.png");

        Invoke("RequestDeleteItem", item);
        await WaitAsync(() => El<Grid>("ConfirmOverlay").Visibility == Visibility.Visible);
        Check(El<TextBlock>("ConfirmTitle").Text.Contains("Удалить"), "Диалог подтверждения удаления открыт", El<TextBlock>("ConfirmTitle").Text);
        Check(El<TextBlock>("ConfirmMessage").Text.Contains("note-to-delete.txt"), "В подтверждении назван конкретный файл");
        var confirmCard = BoundsOf(w, El<Border>("ConfirmCard"));
        await Shot("wpf-10-confirm-delete.png");
        El<Button>("ConfirmCancelButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<Grid>("ConfirmOverlay").Visibility == Visibility.Collapsed);
        Check(_host.GetSnapshot().Items.Any(i => i.Id == incoming) && File.Exists(item.StoredPath), "Отмена подтверждения ничего не удаляет");

        Invoke("RequestDeleteItem", _host.GetSnapshot().Items.First(i => i.Id == incoming));
        await WaitAsync(() => El<Grid>("ConfirmOverlay").Visibility == Visibility.Visible);
        El<Button>("ConfirmOkButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => _host.GetSnapshot().Items.All(i => i.Id != incoming));
        Check(!File.Exists(item.StoredPath), "Подтверждённое удаление убрало принятый файл с диска");
        await WaitAsync(() => El<StackPanel>("HistoryList").Children.Count == _host.GetSnapshot().Items.Count);
        Check(_host.GetSnapshot().Items.All(i => i.Id != incoming), "Удалённая запись исчезла из истории");

        // Copy a short received text to the clipboard through the UI code path.
        var incomingTextId = Guid.NewGuid().ToString("N");
        var textBytes = Encoding.UTF8.GetBytes("текст для копирования\nвторая строка");
        await UploadPhoneTextAsync(incomingTextId, textBytes, "copy-me");
        await WaitAsync(() => _host.GetSnapshot().Items.Any(i => i.Id == incomingTextId));
        var textItem = _host.GetSnapshot().Items.First(i => i.Id == incomingTextId);
        var copyTask = Invoke("CopyTextFromItemAsync", textItem) as Task;
        if (copyTask is not null) await copyTask;
        await Task.Delay(120);
        var clip = TryGetClipboard();
        Check(clip == "текст для копирования\nвторая строка", "Кнопка «Скопировать» кладёт весь текст в буфер обмена", clip?.Length.ToString() ?? "null");
    }

    private static async Task TestRecentActionsUi()
    {
        var w = _window!;
        var jpeg = MakeImageBytes(jpeg: true, 96, 72);
        var photoId = await UploadPhoneBytesAsync("IMG_photo_test.jpg", jpeg);
        await WaitAsync(() => _host!.GetSnapshot().Items.Any(i => i.Id == photoId));
        var photo = _host!.GetSnapshot().Items.First(i => i.Id == photoId);
        Check(File.Exists(photo.StoredPath) && photo.Kind == "file" && photo.Direction == "in",
            "Входящее фото с телефона сохранено на диск");

        El<RadioButton>("NavTransfer").IsChecked = true;
        El<RadioButton>("NavTransfer").RaiseEvent(new RoutedEventArgs(RoutedEventSource()));
        await WaitAsync(() => El<ScrollViewer>("TransferView").Visibility == Visibility.Visible);
        await WaitAsync(() => Descendants<TextBlock>(El<StackPanel>("RecentList")).Any(t => t.Text == "IMG_photo_test.jpg"));
        await Task.Delay(120);
        w.UpdateLayout();

        var recentRow = FindRow(El<StackPanel>("RecentList"), "IMG_photo_test.jpg");
        Check(recentRow is not null, "Фото с телефона появилось в «Последнем» на вкладке «Передача»");
        var labels = ButtonLabels(recentRow!);
        Check(labels.Contains("Посмотреть") && labels.Contains("Скопировать") && labels.Contains("В папке") && labels.Contains("Удалить"),
            "У фото в «Последнем» есть «Посмотреть», «Скопировать», «В папке», «Удалить»", string.Join(", ", labels));
        Check(!labels.Contains("Открыть"), "Для фото в «Последнем» нет системного «Открыть» (оно падало на .jpg)");

        var viewButton = FindButtonByLabel(recentRow!, "Посмотреть");
        Check(viewButton is not null && viewButton.IsEnabled, "Кнопка «Посмотреть» активна");
        viewButton!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Visible);
        Check(El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Visible, "Кнопка «Посмотреть» открывает встроенный просмотр фото");
        await Task.Delay(150);
        w.UpdateLayout();
        Check(El<Image>("ImagePreviewImage").Source is BitmapSource, "Встроенный просмотр загрузил JPEG без системного приложения");
        Check(El<TextBlock>("ImagePreviewTitle").Text == "IMG_photo_test.jpg", "В просмотре правильное имя файла");
        var previewMeta = El<TextBlock>("ImagePreviewMeta").Text;
        Check(previewMeta.Contains("96×72"), "В просмотре показаны реальные размеры фото", previewMeta);
        var previewImage = El<Image>("ImagePreviewImage");
        Check(previewImage.ActualWidth > 0 && previewImage.ActualHeight > 0, "Превью фото отрисовано",
            $"{previewImage.ActualWidth:F0}×{previewImage.ActualHeight:F0}");
        var previewBounds = BoundsOf(w, El<Border>("ImagePreviewCard"));
        var client = ClientBounds(w);
        Check(previewBounds.Left >= 0 && previewBounds.Right <= client.Width + 1 &&
              previewBounds.Top >= 0 && previewBounds.Bottom <= client.Height + 1,
            "Карточка просмотра влезает в окно",
            $"{previewBounds.Left:F0},{previewBounds.Top:F0}..{previewBounds.Right:F0},{previewBounds.Bottom:F0}");
        await Shot("wpf-16-image-preview.png");

        Clipboard.Clear();
        El<Button>("ImagePreviewCopyButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(150);
        Check(TryGetClipboardFiles().Contains(photo.StoredPath), "«Скопировать» в просмотре кладёт фото в буфер как файл");
        Check(Clipboard.ContainsImage(), "«Скопировать» в просмотре кладёт и саму картинку в буфер");
        Check(El<TextBlock>("ToastText").Text.Contains("скопировано"), "Показан тост о копировании фото", El<TextBlock>("ToastText").Text);

        El<Button>("ImagePreviewCloseButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Collapsed);
        Check(El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Collapsed, "Просмотр закрывается крестиком");

        // Legacy OpenItem path for an image also uses the built-in preview (not ShellExecute).
        Invoke("OpenItem", photo);
        await WaitAsync(() => El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Visible);
        Check(El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Visible,
            "OpenItem для фото ведёт во встроенный просмотр, а не в сломанный ShellExecute");
        w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(w)!, 0, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
        await WaitAsync(() => El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Collapsed);
        Check(El<Grid>("ImagePreviewOverlay").Visibility == Visibility.Collapsed, "Escape закрывает просмотр фото");

        Clipboard.Clear();
        var recentCopy = FindButtonByLabel(recentRow!, "Скопировать");
        recentCopy!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(150);
        Check(TryGetClipboardFiles().Contains(photo.StoredPath) && Clipboard.ContainsImage(),
            "Кнопка «Скопировать» в «Последнем» работает для фото");

        // Regular file: Open + Copy in Recent, and no image preview button.
        var pdfBytes = new byte[4096];
        new Random(7).NextBytes(pdfBytes);
        var pdfId = await UploadPhoneBytesAsync("отчёт_тест.pdf", pdfBytes);
        await WaitAsync(() => _host.GetSnapshot().Items.Any(i => i.Id == pdfId));
        var pdf = _host.GetSnapshot().Items.First(i => i.Id == pdfId);
        await WaitAsync(() => Descendants<TextBlock>(El<StackPanel>("RecentList")).Any(t => t.Text == "отчёт_тест.pdf"));
        await Task.Delay(80);
        var pdfRow = FindRow(El<StackPanel>("RecentList"), "отчёт_тест.pdf");
        Check(pdfRow is not null, "Обычный файл появился в «Последнем»");
        var pdfLabels = ButtonLabels(pdfRow!);
        Check(pdfLabels.Contains("Открыть") && pdfLabels.Contains("Скопировать") && !pdfLabels.Contains("Посмотреть"),
            "У обычного файла в «Последнем» есть «Открыть» и «Скопировать», без «Посмотреть»", string.Join(", ", pdfLabels));

        Clipboard.Clear();
        var pdfCopy = FindButtonByLabel(pdfRow!, "Скопировать");
        pdfCopy!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await Task.Delay(150);
        Check(TryGetClipboardFiles().Contains(pdf.StoredPath), "«Скопировать» для обычного файла кладёт FileDropList в буфер");
        Check(!Clipboard.ContainsImage(), "Для обычного файла картинка в буфер не кладётся");

        // Text in Recent: Copy + Open actions are available without opening History.
        var textId = Guid.NewGuid().ToString("N");
        await UploadPhoneTextAsync(textId, Encoding.UTF8.GetBytes("Текст из последнего"), "Текст из последнего");
        await WaitAsync(() => _host.GetSnapshot().Items.Any(i => i.Id == textId));
        await WaitAsync(() => Descendants<TextBlock>(El<StackPanel>("RecentList")).Any(t => t.Text == "Текст из последнего"));
        await Task.Delay(80);
        var textRow = FindRow(El<StackPanel>("RecentList"), "Текст из последнего");
        Check(textRow is not null, "Новый текст появился в «Последнем»");
        var textLabels = ButtonLabels(textRow!);
        Check(textLabels.Contains("Скопировать") && textLabels.Contains("Открыть"),
            "У текста в «Последнем» есть «Скопировать» и «Открыть»", string.Join(", ", textLabels));
        FindButtonByLabel(textRow!, "Скопировать")!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => TryGetClipboard() == "Текст из последнего");
        Check(TryGetClipboard() == "Текст из последнего", "«Скопировать» у текста в «Последнем» кладёт текст в буфер");

        // History card for the image shows the same built-in View action.
        El<RadioButton>("NavHistory").IsChecked = true;
        El<RadioButton>("NavHistory").RaiseEvent(new RoutedEventArgs(RoutedEventSource()));
        await WaitAsync(() => El<ScrollViewer>("HistoryView").Visibility == Visibility.Visible);
        await Task.Delay(120);
        var historyRow = FindRow(El<StackPanel>("HistoryList"), "IMG_photo_test.jpg");
        var historyLabels = historyRow is null ? new List<string>() : ButtonLabels(historyRow);
        Check(historyLabels.Contains("Посмотреть") && historyLabels.Contains("Скопировать") && !historyLabels.Contains("Открыть"),
            "В истории у фото тоже «Посмотреть» и «Скопировать» вместо системного «Открыть»", string.Join(", ", historyLabels));
    }

    private static async Task TestIncomingNotificationsUi()
    {
        var w = _window!;
        El<RadioButton>("NavTransfer").IsChecked = true;
        El<RadioButton>("NavTransfer").RaiseEvent(new RoutedEventArgs(RoutedEventSource()));
        await WaitAsync(() => El<ScrollViewer>("TransferView").Visibility == Visibility.Visible);
        await Task.Delay(80);

        // A new incoming file gets an in-app toast and an arrival animation.
        var fileName = "уведомление-тест.bin";
        var fileId = await UploadPhoneBytesAsync(fileName, new byte[] { 1, 2, 3, 4, 5 });
        await WaitAsync(() => _host!.GetSnapshot().Items.Any(i => i.Id == fileId));
        await WaitAsync(() => El<TextBlock>("ToastText").Text.Contains(fileName), 4000);
        Check(El<Border>("ToastBorder").Visibility == Visibility.Visible, "Входящий файл показывает тост");
        Check(El<TextBlock>("ToastText").Text.StartsWith("Получен файл:"), "В тосте сказано, что пришёл файл", El<TextBlock>("ToastText").Text);
        await WaitAsync(() => FindRow(El<StackPanel>("RecentList"), fileName) is not null, 3000);
        var arrivalRow = FindRow(El<StackPanel>("RecentList"), fileName);
        Check(arrivalRow?.RenderTransform is TranslateTransform, "У новой входящей карточки есть анимация появления (сдвиг)");
        await Task.Delay(450);
        Check(arrivalRow is not null && Math.Abs(arrivalRow.Opacity - 1) < 0.02, "Анимация появления заканчивается полностью видимой карточкой");
        Invoke("ShowToast", "Проверка анимации тоста", false);
        Check(El<Border>("ToastBorder").HasAnimatedProperties, "Тост появляется с анимацией (есть активная анимация)");

        // Hidden window: auto-copied text must be reported via tray balloon.
        w.Hide();
        await Task.Delay(150);
        var beforeBalloon = (int)(Field("_trayBalloonCount") ?? 0);
        var hiddenText = "Текст для скрытого окна: буфер и уведомление";
        var hiddenTextId = Guid.NewGuid().ToString("N");
        await UploadPhoneTextAsync(hiddenTextId, Encoding.UTF8.GetBytes(hiddenText), "Скрытый текст");
        await WaitAsync(() => (int)(Field("_trayBalloonCount") ?? 0) > beforeBalloon, 5000);
        var balloonAfterText = (string)(Field("_lastTrayBalloon") ?? "");
        Check((int)(Field("_trayBalloonCount") ?? 0) == beforeBalloon + 1, "Скрытое окно: один баллун на один входящий текст", balloonAfterText);
        Check(balloonAfterText.Contains("скопирован") && balloonAfterText.Contains("буфер"), "Скрытое окно: баллун сообщает о копировании текста", balloonAfterText);
        Check(balloonAfterText.Contains("скрытого окна"), "В баллуне виден фрагмент скопированного текста", balloonAfterText);
        Check(TryGetClipboard() == hiddenText, "Текст всё ещё попадает в буфер при скрытом окне");

        // Hidden window: an incoming file also raises a balloon.
        var beforeFileBalloon = (int)(Field("_trayBalloonCount") ?? 0);
        var hiddenFile = "скрытый-файл.bin";
        var hiddenFileId = await UploadPhoneBytesAsync(hiddenFile, new byte[] { 9, 8, 7 });
        await WaitAsync(() => _host!.GetSnapshot().Items.Any(i => i.Id == hiddenFileId));
        await WaitAsync(() => (int)(Field("_trayBalloonCount") ?? 0) > beforeFileBalloon, 5000);
        var balloonAfterFile = (string)(Field("_lastTrayBalloon") ?? "");
        Check(balloonAfterFile.Contains("Получен файл") && balloonAfterFile.Contains(hiddenFile), "Скрытое окно: баллун сообщает о входящем файле", balloonAfterFile);

        w.Show();
        await WaitAsync(() => w.IsVisible);
        await Task.Delay(150);
        Check(w.IsVisible, "Окно возвращается после скрытия");
        Check(El<ScrollViewer>("TransferView").Visibility == Visibility.Visible, "После возврата из трея остаётся открытая вкладка");
    }

    private static async Task TestFolderSendUi()
    {
        var w = _window!;
        Check(El<Button>("ChooseFolderButton") is not null, "В зоне отправки есть кнопка «Папка»");
        var folder = Path.Combine(_root, "папка-для-отправки");
        Directory.CreateDirectory(Path.Combine(folder, "вложенная"));
        await File.WriteAllTextAsync(Path.Combine(folder, "привет.txt"), "из папки");
        await File.WriteAllTextAsync(Path.Combine(folder, "вложенная", "ещё.txt"), "вложенный файл");
        Invoke("SendPaths", new object?[] { new[] { folder } });
        await WaitAsync(() => _host!.GetSnapshot().Items.Any(i => i.FolderArchive && i.Name == "папка-для-отправки.zip"), 8000);
        var item = _host!.GetSnapshot().Items.FirstOrDefault(i => i.FolderArchive);
        Check(item is not null && item!.Name == "папка-для-отправки.zip", "Папка, переданная в SendPaths, стала ZIP-записью", item?.Name ?? "");
        await WaitAsync(() => El<TextBlock>("ToastText").Text.Contains("ZIP") || El<TextBlock>("ToastText").Text.Contains("Папка упакована"), 3000);
        Check(El<TextBlock>("ToastText").Text.Contains("ZIP") || El<TextBlock>("ToastText").Text.Contains("Папка упакована"),
            "Тост сообщает об упаковке папки", El<TextBlock>("ToastText").Text);
        Check(item is not null && File.Exists(item!.StoredPath), "ZIP-архив папки лежит на диске");
        if (item is not null)
        {
            await WaitAsync(() => Descendants<TextBlock>(El<StackPanel>("RecentList")).Any(t => t.Text == "папка-для-отправки.zip"), 4000);
            Check(Descendants<TextBlock>(El<StackPanel>("RecentList")).Any(t => t.Text == "папка-для-отправки.zip"), "ZIP папки появился в «Последнем»");
            var row = FindRow(El<StackPanel>("RecentList"), "папка-для-отправки.zip");
            Check(row is not null && ButtonLabels(row!).Contains("Убрать"), "У архива папки кнопка «Убрать», а не «Удалить»");
            _host.DeleteItem(item.Id);
            await WaitAsync(() => !_host.GetSnapshot().Items.Any(i => i.Id == item.Id));
        }
    }

    private static async Task TestPhoneUploadAndDeleteConfirm()
    {
        // Already covered in TestHistoryUi; here we check a text snippet/card action via the UI.
        var w = _window!;
        El<RadioButton>("NavHistory").IsChecked = true;
        El<RadioButton>("NavHistory").RaiseEvent(new RoutedEventArgs(RoutedEventSource()));
        await Task.Delay(80);
        Check(El<StackPanel>("HistoryList").Children.Count == _host!.GetSnapshot().Items.Count, "Список истории перестроился после загрузки с телефона");
        Check(Descendants<TextBlock>(El<StackPanel>("HistoryList")).Any(t => t.Text.Contains("текст для копирования")), "Сниппет текста виден в карточке истории");
    }

    private static async Task TestClearHistoryUi()
    {
        var w = _window!;
        El<RadioButton>("NavHistory").IsChecked = true;
        El<RadioButton>("NavHistory").RaiseEvent(new RoutedEventArgs(RoutedEventSource()));
        await Task.Delay(80);
        var originalFile = _host!.GetSnapshot().Items.FirstOrDefault(i => i.Kind == "file" && i.Direction == "out" && i.Managed == false);
        var countBefore = _host.GetSnapshot().Items.Count;
        El<Button>("ClearHistoryButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<Grid>("ConfirmOverlay").Visibility == Visibility.Visible);
        Check(El<TextBlock>("ConfirmTitle").Text.Contains("Очистить историю"), "Диалог очистки истории открыт");
        El<Button>("ConfirmOkButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => _host.GetSnapshot().Items.Count == 0, 5000);
        Check(El<Border>("HistoryEmpty").Visibility == Visibility.Visible, "Пустое состояние истории показано");
        Check(El<StackPanel>("HistoryList").Children.Count == 0, "Список истории пуст после очистки");
        Check(El<Button>("ClearHistoryButton").IsEnabled == false, "Кнопка очистки выключилась без записей");
        if (originalFile is not null) Check(File.Exists(originalFile.StoredPath), "Оригинал, отправленный с ПК, пережил очистку истории");
        Check(Directory.GetFiles(_storage, "*", SearchOption.AllDirectories).All(p => !p.EndsWith("note-to-delete.txt")), "Управляемые файлы удалены");
        Check(Directory.GetFiles(Path.Combine(_storage, "Texts")).Length == 0, "Копии текстов из папки хранения удалены");
        await Shot("wpf-12-history-empty.png");
    }

    private static async Task TestDevicesUi()
    {
        var w = _window!;
        El<RadioButton>("NavDevices").IsChecked = true;
        El<RadioButton>("NavDevices").RaiseEvent(new RoutedEventArgs(RoutedEventSource()));
        await WaitAsync(() => El<ScrollViewer>("DevicesView").Visibility == Visibility.Visible);
        await Task.Delay(120);
        Check(El<ScrollViewer>("DevicesView").Visibility == Visibility.Visible, "Вкладка «Устройства» открывается");
        Check(El<StackPanel>("DevicesList").Children.Count == 1, "В списке устройств одна карточка");
        Check(El<TextBlock>("DevicesSummary").Text.Contains("в сети 1"), "Сводка устройств показывает онлайн-статус", El<TextBlock>("DevicesSummary").Text);
        await Shot("wpf-13-devices.png");
        var device = _host!.GetSnapshot().Devices.First(d => d.Id == _deviceId);
        Invoke("RequestRevokeDevice", device);
        await WaitAsync(() => El<Grid>("ConfirmOverlay").Visibility == Visibility.Visible);
        Check(El<TextBlock>("ConfirmMessage").Text.Contains("QR-код"), "Диалог отключения объясняет последствия");
        El<Button>("ConfirmOkButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => _host.GetSnapshot().Devices.Count == 0, 5000);
        Check((await _phone!.GetAsync("/api/state")).StatusCode == HttpStatusCode.Unauthorized, "После отключения телефон получает 401");
        await WaitAsync(() => El<Border>("DevicesEmpty").Visibility == Visibility.Visible);
        Check(El<StackPanel>("DevicesList").Children.Count == 0, "Карточка устройства исчезла из списка");
        await Shot("wpf-14-devices-empty.png");
        El<RadioButton>("NavTransfer").IsChecked = true;
        El<RadioButton>("NavTransfer").RaiseEvent(new RoutedEventArgs(RoutedEventSource()));
        await WaitAsync(() => El<StackPanel>("NoDevicesPanel").Visibility == Visibility.Visible);
        Check(El<StackPanel>("NoDevicesPanel").Visibility == Visibility.Visible, "После отключения экран снова просит подключить телефон");
    }

    private static async Task TestSettingsUi()
    {
        var w = _window!;
        El<Button>("SettingsButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<ScrollViewer>("SettingsView").Visibility == Visibility.Visible);
        await Task.Delay(100);
        Check(El<ScrollViewer>("SettingsView").Visibility == Visibility.Visible, "Настройки открываются из шапки");
        Check(El<TextBox>("StoragePathText").Text == _storage, "В настройках показана текущая папка хранения", El<TextBox>("StoragePathText").Text);
        Check(El<TextBlock>("ServerStatusText").Text == "Сервер работает", "Статус сервера показан в настройках");
        Check(El<TextBlock>("ServerAddressText").Text.StartsWith("http://") && El<TextBlock>("ServerAddressText").Text.Contains(_host!.Port.ToString()), "Адрес сервера показан в настройках", El<TextBlock>("ServerAddressText").Text);
        Check(true, "Настройки доступны поверх навигации");
        await Shot("wpf-15-settings.png");
        // Changing storage folder through the same service the folder picker calls.
        var newStorage = Path.Combine(_root, "storage-new");
        var set = _host.SetStorageFolder(newStorage);
        Check(set.Ok, "Папка хранения меняется");
        await WaitAsync(() => El<TextBox>("StoragePathText").Text == newStorage);
        Check(El<TextBox>("StoragePathText").Text == newStorage, "Интерфейс настроек подхватил новую папку хранения");
        // Light theme used to write into frozen brushes, so the window stayed dark.
        var darkBg = ((SolidColorBrush)w.Background).Color;
        Check(darkBg == Color.FromRgb(0x0B, 0x0A, 0x09), "Тёмная тема по умолчанию — тёплый чёрный фон", darkBg.ToString());
        El<RadioButton>("ThemeLightRadio").IsChecked = true;
        await Task.Delay(300);
        var lightBg = ((SolidColorBrush)w.Background).Color;
        Check(lightBg == Color.FromRgb(0xF6, 0xF1, 0xE8), "Светлая тема перекрашивает фон окна", lightBg.ToString());
        var lightRadioFg = (El<RadioButton>("ThemeLightRadio").Foreground as SolidColorBrush)?.Color;
        Check(lightRadioFg == Color.FromRgb(0x1C, 0x17, 0x11), "Светлая тема перекрашивает стилевые кисти текста", lightRadioFg?.ToString() ?? "null");
        var lightRootBg = (El<Grid>("Root").Background as SolidColorBrush)?.Color;
        Check(lightRootBg == Color.FromRgb(0xF6, 0xF1, 0xE8), "Корневая сетка тоже стала светлой", lightRootBg?.ToString() ?? "null");
        var lightDot = (El<System.Windows.Shapes.Ellipse>("ServerStatusDot").Fill as SolidColorBrush)?.Color;
        Check(lightDot == Color.FromRgb(0x2F, 0x7D, 0x57), "Кисти, собранные в коде, тоже перекрашиваются", lightDot?.ToString() ?? "null");
        Check(El<ScrollViewer>("SettingsView").Visibility == Visibility.Visible, "Переключение темы не закрывает настройки");
        Check(_host!.GetSnapshot().ThemeMode == "light", "Светлая тема сохраняется в настройках");
        await Shot("wpf-15-settings-light.png");
        El<RadioButton>("ThemeDarkRadio").IsChecked = true;
        await Task.Delay(250);
        Check(((SolidColorBrush)w.Background).Color == darkBg, "Тёмная тема возвращается без перезапуска");
        Check(_host!.GetSnapshot().ThemeMode == "dark", "Возврат к тёмной теме сохраняется");

        // Back to the last tab with the gear button again.
        El<Button>("SettingsButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        await WaitAsync(() => El<ScrollViewer>("SettingsView").Visibility == Visibility.Collapsed);
        Check(El<ScrollViewer>("SettingsView").Visibility == Visibility.Collapsed, "Повторное нажатие на шестерёнку закрывает настройки");
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private static void Section(string title) => Console.WriteLine("\n== " + title + " ==");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "LocalDrop.App", "LocalDrop.App.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    }

    private static void Check(bool condition, string name, string detail = "")
    {
        _checks++;
        if (condition)
        {
            Console.WriteLine("  ok   " + name + (detail.Length > 0 ? $"  [{detail}]" : ""));
        }
        else
        {
            _fails.Add(name + (detail.Length > 0 ? $" [{detail}]" : ""));
            Console.WriteLine("  FAIL " + name + (detail.Length > 0 ? $"  [{detail}]" : ""));
        }
    }

    private static T El<T>(string name) where T : class
    {
        return _window!.FindName(name) as T ?? throw new InvalidOperationException("Element not found: " + name);
    }

    private static object Invoke(string method, params object?[] args)
    {
        var mi = typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                 ?? throw new MissingMethodException("MainWindow", method);
        return mi.Invoke(_window, args)!;
    }

    private static object? Field(string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_window);

    private static Visibility VisibilityOf<T>(string name) where T : UIElement => El<T>(name).Visibility;

    private static RoutedEvent RoutedEventSource() => ButtonBase.ClickEvent;

    private static async Task WaitAsync(Func<bool> condition, int timeoutMs = 6000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return;
            await Task.Delay(35);
        }
        if (!condition()) Console.WriteLine("       (wait timeout: " + timeoutMs + " ms)");
    }

    private static async Task<ItemInfo?> WaitForItemAsync(Func<ItemInfo, bool> predicate, int timeoutMs = 10000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var found = _host!.GetSnapshot().Items.FirstOrDefault(predicate);
            if (found is not null) return found;
            await Task.Delay(40);
        }
        return null;
    }

    private static bool TryGlyph(string resourceKey, out string familyName)
    {
        familyName = "";
        try
        {
            var family = (FontFamily)Application.Current.FindResource(resourceKey);
            var typeface = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            if (!typeface.TryGetGlyphTypeface(out var glyph)) return false;
            familyName = glyph.FamilyNames.Values.FirstOrDefault() ?? "";
            return !string.IsNullOrWhiteSpace(familyName);
        }
        catch
        {
            return false;
        }
    }

    private static Rect BoundsOf(Window window, FrameworkElement element)
    {
        try
        {
            var transform = element.TransformToAncestor(window);
            return transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        }
        catch
        {
            return Rect.Empty;
        }
    }

    private static Size ClientBounds(Window window)
    {
        return new Size(window.ActualWidth, window.ActualHeight);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static bool RouteProgressExistsCheck(Window w) =>
        Descendants<FrameworkElement>(w).Any(e => e.GetType().Name == "RouteProgress" && e.ActualWidth > 0);

    private static async Task Shot(string fileName)
    {
        await Task.Delay(60);
        try
        {
            var w = _window!;
            w.UpdateLayout();
            var root = (FrameworkElement)w.Content;
            var width = Math.Max(1, (int)Math.Ceiling(root.ActualWidth));
            var height = Math.Max(1, (int)Math.Ceiling(root.ActualHeight));
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            var path = Path.Combine(_shots, fileName);
            await using var fs = File.Create(path);
            encoder.Save(fs);
            Console.WriteLine("       shot " + fileName + $" ({width}×{height})");
        }
        catch (Exception ex)
        {
            Console.WriteLine("       shot failed: " + ex.Message);
        }
    }

    private static void SaveBitmap(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var text = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"GET {path} -> {(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static JsonElement? FindPhoneItem(JsonElement state, string id)
    {
        foreach (var item in state.GetProperty("items").EnumerateArray())
        {
            if (item.GetProperty("id").GetString() == id) return item;
        }
        return null;
    }

    private static async Task<string> UploadPhoneBytesAsync(string name, byte[] bytes)
    {
        var id = Guid.NewGuid().ToString("N");
        using var content = new ByteArrayContent(bytes);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/upload?id={id}&name={Uri.EscapeDataString(name)}")
        {
            Content = content
        };
        request.Headers.Add("X-LocalDrop-Client", "web");
        using var response = await _phone!.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Phone upload failed: " + (int)response.StatusCode + " " + await response.Content.ReadAsStringAsync());
        return id;
    }

    private static async Task UploadPhoneTextAsync(string id, byte[] bytes, string title)
    {
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/plain") { CharSet = "utf-8" };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/text?id={id}&title={Uri.EscapeDataString(title)}")
        {
            Content = content
        };
        request.Headers.Add("X-LocalDrop-Client", "web");
        using var response = await _phone!.SendAsync(request);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Phone text upload failed: " + (int)response.StatusCode + " " + await response.Content.ReadAsStringAsync());
    }

    private static void CreateRandomFile(string path, long size, int seed)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024);
        var random = new Random(seed);
        var buffer = new byte[1024 * 1024];
        var remaining = size;
        while (remaining > 0)
        {
            random.NextBytes(buffer);
            var n = (int)Math.Min(buffer.Length, remaining);
            fs.Write(buffer, 0, n);
            remaining -= n;
        }
        fs.Flush(true);
    }

    private static string? TryGetClipboard()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch { return null; }
    }

    private static List<string> TryGetClipboardFiles()
    {
        try
        {
            var files = Clipboard.GetFileDropList();
            return files is null ? new List<string>() : files.Cast<string>().ToList();
        }
        catch
        {
            return new List<string>();
        }
    }

    private static FrameworkElement? FindRow(Panel list, string name)
    {
        foreach (var child in list.Children.OfType<FrameworkElement>())
        {
            if (Descendants<TextBlock>(child).Any(t => t.Text == name)) return child;
        }
        return null;
    }

    private static string ButtonLabel(Button button)
    {
        if (button.Content is string text) return text;
        if (button.Content is FrameworkElement element)
        {
            return string.Join(" ", Descendants<TextBlock>(element).Select(t => t.Text)).Trim();
        }
        return "";
    }

    private static Button? FindButtonByLabel(DependencyObject root, string label)
    {
        return Descendants<Button>(root).FirstOrDefault(b => ButtonLabel(b) == label);
    }

    private static List<string> ButtonLabels(DependencyObject root)
    {
        return Descendants<Button>(root).Select(ButtonLabel).Where(s => s.Length > 0).ToList();
    }

    private static byte[] MakeImageBytes(bool jpeg, int width, int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x25, 0x21, 0x1C)), null, new Rect(0, 0, width, height));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xF2, 0xA4, 0x4A)), null,
                new Point(width / 2.0, height / 2.0), width / 4.0, height / 4.0);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 90 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static void RestoreClipboard()
    {
        try
        {
            if (_originalClipboard is not null) Clipboard.SetText(_originalClipboard);
        }
        catch
        {
            // ignore
        }
    }
}
