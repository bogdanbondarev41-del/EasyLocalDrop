using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using LocalDrop.Core;

namespace LocalDrop.App;

public partial class App : Application
{
    private LocalDropHost? _host;
    private MainWindow? _window;
    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private bool _ownsMutex;
    private bool _started;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var dataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalDrop");
        int? portArg = null;
        for (var i = 0; i < e.Args.Length; i++)
        {
            var arg = e.Args[i];
            if (arg == "--data-dir" && i + 1 < e.Args.Length) dataDir = e.Args[++i];
            else if (arg.StartsWith("--data-dir=", StringComparison.Ordinal)) dataDir = arg["--data-dir=".Length..];
            else if (arg == "--port" && i + 1 < e.Args.Length && int.TryParse(e.Args[++i], out var p1)) portArg = p1;
            else if (arg.StartsWith("--port=", StringComparison.Ordinal) && int.TryParse(arg["--port=".Length..], out var p2)) portArg = p2;
        }
        dataDir = Path.GetFullPath(dataDir);

        var keyBytes = SHA256.HashData(Encoding.UTF8.GetBytes(dataDir.ToLowerInvariant()));
        var key = Convert.ToHexString(keyBytes)[..12];
        var mutexName = "LocalDrop.Instance." + key;
        var showEventName = "LocalDrop.Show." + key;

        _mutex = new Mutex(true, mutexName, out var createdNew);
        if (!createdNew)
        {
            try
            {
                using var existing = EventWaitHandle.OpenExisting(showEventName);
                existing.Set();
            }
            catch
            {
                // The first instance may still be starting; nothing more to do.
            }
            Shutdown(0);
            return;
        }

        _ownsMutex = true;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);
        var listener = new Thread(ListenForShowRequests)
        {
            IsBackground = true,
            Name = "LocalDrop.ShowListener"
        };
        listener.Start();

        try
        {
            _host = new LocalDropHost(dataDir, storageOverride: null, preferredPort: portArg);
            await _host.StartAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error("EasyLocalDrop startup failed", ex);
            var diagnostics = $"EasyLocalDrop diagnostics\nВерсия: {LocalDropHost.Version}\nКод ошибки: LD-START-01\n" +
                              $"Время: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\nОС: {Environment.OSVersion.VersionString}\n" +
                              $"Ошибка: {ex}";
            try
            {
                new ErrorDialog(
                    "EasyLocalDrop не запустился",
                    "Не получилось запустить сервер и окно приложения. Чаще всего порт уже занят другой копией или программой. " +
                    "Закрой лишнее окно и попробуй снова. Технические детали — в диагностике ниже.",
                    diagnostics).ShowDialog();
            }
            catch
            {
                MessageBox.Show(
                    "Не удалось запустить EasyLocalDrop.\n\n" + ex.Message +
                    "\n\nПопробуйте закрыть программу, которая уже использует порт, и запустить EasyLocalDrop снова.",
                    "EasyLocalDrop", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            CleanupInstance();
            Shutdown(1);
            return;
        }

        _started = true;
        _window = new MainWindow(_host);
        SessionEnding += App_SessionEnding;
        _window.Show();
    }

    private void ListenForShowRequests()
    {
        try
        {
            var handle = _showEvent;
            if (handle is null) return;
            while (handle.WaitOne())
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_window is not null) _window.ShowFromTray();
                }));
            }
        }
        catch (ObjectDisposedException)
        {
            // Application is exiting.
        }
        catch (Exception ex)
        {
            AppLog.Error("Show-request listener failed", ex);
        }
    }

    private void App_SessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        _window?.PrepareForSystemShutdown();
    }

    private void CleanupInstance()
    {
        try
        {
            if (_ownsMutex)
            {
                _ownsMutex = false;
                _mutex?.ReleaseMutex();
            }
        }
        catch
        {
            // ignore
        }
        _mutex?.Dispose();
        _mutex = null;
        _showEvent?.Dispose();
        _showEvent = null;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_started && _host is not null)
        {
            try
            {
                _host.Shutdown();
                _host.DisposeAsync().AsTask().Wait(TimeSpan.FromMilliseconds(1800));
            }
            catch (Exception ex)
            {
                AppLog.Error("LocalDrop exit cleanup failed", ex);
            }
        }
        CleanupInstance();
        base.OnExit(e);
    }
}
