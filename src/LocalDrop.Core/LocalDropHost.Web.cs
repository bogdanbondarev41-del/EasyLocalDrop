using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LocalDrop.Core;

internal sealed class SseClient
{
    public string DeviceId { get; init; } = "";
    public Channel<bool> Channel { get; } = System.Threading.Channels.Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropWrite
        });
}

public sealed partial class LocalDropHost
{
    private static readonly JsonSerializerOptions HttpJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const string PageSecurityPolicy =
        "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; script-src 'self'; " +
        "connect-src 'self'; font-src 'self'; object-src 'none'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    // ---------------------------------------------------------------------
    // Lifecycle
    // ---------------------------------------------------------------------

    public async Task StartAsync(int? portOverride = null, bool persistPort = true)
    {
        if (_running) return;

        var preferred = portOverride ?? _store.Settings.Port;
        Exception? lastError = null;
        var attempts = preferred == 0 ? 1 : 20;
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var candidate = preferred == 0 ? 0 : preferred + attempt;
            if (candidate != 0 && !IsPortFree(candidate)) continue;

            WebApplication? app = null;
            try
            {
                app = BuildWebApp(candidate);
                await app.StartAsync();
                var actualPort = ResolveBoundPort(app, candidate);
                _app = app;
                _port = actualPort;
                _running = true;
                _lastRuntimeSignature = "";
                if (persistPort && actualPort != _store.Settings.Port)
                {
                    lock (_store.Gate)
                    {
                        _store.Settings.Port = actualPort;
                        _store.SaveSettings();
                    }
                }
                AppLog.Info($"Local server started on port {actualPort}");
                GetPairingInfo(forceNew: false);
                StartTransferWatchdog();
                StartDiscoveryBroadcast();
                Notify();
                return;
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                lastError = ex;
                if (app is not null)
                {
                    try { await app.DisposeAsync(); } catch { /* ignore */ }
                }
            }
        }

        throw new InvalidOperationException("Не удалось запустить локальный сервер", lastError);
    }

    public async Task StopAsync()
    {
        if (!_running || _app is null) return;
        var app = _app;
        _app = null;
        _running = false;

        Shutdown();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            AppLog.Error("Server stop failed", ex);
        }
        try { await app.DisposeAsync(); } catch { /* ignore */ }
        AppLog.Info("Local server stopped");
        Notify();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int ResolveBoundPort(WebApplication app, int requested)
    {
        if (requested > 0) return requested;
        var server = app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        foreach (var address in addresses ?? Array.Empty<string>())
        {
            var normalized = address
                .Replace("://+", "://localhost", StringComparison.Ordinal)
                .Replace("://*", "://localhost", StringComparison.Ordinal)
                .Replace("://0.0.0.0", "://127.0.0.1", StringComparison.Ordinal)
                .Replace("://[::]", "://[::1]", StringComparison.Ordinal);
            var bracket = normalized.IndexOf('[');
            if (bracket >= 0)
            {
                var closing = normalized.IndexOf(']', bracket);
                if (closing > bracket)
                {
                    normalized = normalized[..bracket] + normalized[bracket..(closing + 1)] + normalized[(closing + 1)..];
                }
            }
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri)) return uri.Port;
        }
        return requested;
    }

    // ---------------------------------------------------------------------
    // Pipeline and endpoints
    // ---------------------------------------------------------------------

    private WebApplication BuildWebApp(int port)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ApplicationName = typeof(LocalDropHost).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(port);
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = null;
            options.Limits.MinRequestBodyDataRate = null;
            options.Limits.MinResponseDataRate = null;
            options.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(10);
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(30);
        });

        var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            var host = ctx.Request.Host.Host.Trim('[', ']');
            if (!host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && !IPAddress.TryParse(host, out _))
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync("Invalid host");
                return;
            }
            if (_port > 0 && ctx.Request.Host.Port is int requestPort && requestPort != _port)
            {
                ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync("Invalid host");
                return;
            }

            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            ctx.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            ctx.Response.Headers["Content-Security-Policy"] = PageSecurityPolicy;
            ctx.Response.Headers.CacheControl = "no-store";
            await next();
        });

        app.MapGet("/", ServeRootAsync);
        app.MapGet("/welcome", (HttpContext ctx) =>
            ServeEmbeddedAsync(ctx, "wwwroot/welcome.html", "text/html; charset=utf-8"));
        app.MapGet("/p/{code}", PairAsync);
        app.MapGet("/handoff/{token}", HandoffAsync);
        app.MapGet("/health", (HttpContext ctx) =>
            WriteJsonAsync(ctx, 200, new
            {
                ok = true, name = AppName, version = Version, pcName = PcName,
                confirmPairing = ConfirmPairing
            }));
        app.MapGet("/favicon.ico", (HttpContext ctx) =>
            ServeEmbeddedAsync(ctx, "wwwroot/assets/favicon.ico", "image/x-icon"));
        app.MapGet("/assets/{**path}", ServeAssetAsync);

        app.MapGet("/api/state", ApiStateAsync);
        app.MapGet("/api/events", ApiEventsAsync);
        app.MapPost("/api/upload", ApiUploadAsync);
        app.MapPost("/api/text", ApiUploadTextAsync);
        app.MapPost("/api/handoff", ApiCreateHandoffAsync);
        app.MapPost("/api/pair/request", ApiPairRequestAsync);
        app.MapGet("/api/pair/status", ApiPairStatusAsync);
        app.MapGet("/pair/claim", PairClaimAsync);
        app.MapPost("/api/disconnect", ApiDisconnectAsync);
        app.MapPost("/api/transfers/{id}/cancel", ApiCancelTransferAsync);
        app.MapGet("/api/items/{id}/download", ApiDownloadItemAsync);
        app.MapGet("/api/items/{id}/text", ApiTextPreviewAsync);

        app.MapFallback(async ctx =>
        {
            if (ctx.Response.HasStarted) return;
            if (ctx.Request.Path.StartsWithSegments("/api"))
            {
                await WriteJsonErrorAsync(ctx, 404, "Не найдено");
            }
            else
            {
                ctx.Response.StatusCode = 404;
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync("Не найдено");
            }
        });

        return app;
    }

    private async Task ServeRootAsync(HttpContext ctx)
    {
        var device = Authenticate(ctx);
        if (device is null)
        {
            ctx.Response.Cookies.Delete(SessionCookieName);
            ctx.Response.StatusCode = StatusCodes.Status302Found;
            ctx.Response.Headers.Location = "/welcome";
            return;
        }
        await ServeEmbeddedAsync(ctx, "wwwroot/index.html", "text/html; charset=utf-8");
    }

    private async Task PairAsync(HttpContext ctx, string code)
    {
        var request = CreatePairingRequest(code, ctx.Request.Headers.UserAgent.ToString(), RemoteIp(ctx), null, "qr");
        if (request is null)
        {
            await ServeEmbeddedAsync(ctx, "wwwroot/pair-expired.html", "text/html; charset=utf-8",
                StatusCodes.Status410Gone);
            return;
        }

        var status = GetPairingRequestStatus(request.Id, request.Secret);
        if (status is null || status.Status is "rejected" or "expired")
        {
            await ServeEmbeddedAsync(ctx, "wwwroot/pair-expired.html", "text/html; charset=utf-8",
                StatusCodes.Status410Gone);
            return;
        }
        if (status.Status == "approved" && status.Token is not null)
        {
            AppendSessionCookie(ctx, status.Token, SameSiteMode.Strict);
            ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
            ctx.Response.Headers.Location = "/";
            AppLog.Info("Paired device via QR (confirmation disabled)");
            return;
        }

        var template = await ReadEmbeddedTextAsync("wwwroot/pair-pending.html");
        if (template is null)
        {
            await WriteJsonErrorAsync(ctx, 500, "Страница ожидания подключения недоступна");
            return;
        }
        var html = template
            .Replace("__ID__", WebUtility.HtmlEncode(request.Id))
            .Replace("__SECRET__", WebUtility.HtmlEncode(request.Secret));
        await WriteHtmlAsync(ctx, StatusCodes.Status200OK, html);
    }

    private async Task PairClaimAsync(HttpContext ctx)
    {
        var status = GetPairingRequestStatus(ctx.Request.Query["id"].ToString(), ctx.Request.Query["secret"].ToString());
        if (status is null || status.Status != "approved" || status.Token is null)
        {
            ctx.Response.StatusCode = StatusCodes.Status409Conflict;
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            await ctx.Response.WriteAsync("Подключение ещё не подтверждено или запрос устарел. Вернитесь на ПК и отсканируйте новый QR.", ctx.RequestAborted);
            return;
        }
        AppendSessionCookie(ctx, status.Token, SameSiteMode.Lax);
        ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
        ctx.Response.Headers.Location = "/";
        AppLog.Info("Browser pairing confirmed and session issued");
    }

    private static string RemoteIp(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        if (ip is null) return "неизвестен";
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : ip.ToString();
    }

    private static void AppendSessionCookie(HttpContext ctx, string token, SameSiteMode sameSite)
    {
        ctx.Response.Cookies.Append(SessionCookieName, token, new CookieOptions
        {
            HttpOnly = true,
            SameSite = sameSite,
            Secure = false,
            Path = "/",
            MaxAge = TimeSpan.FromDays(365),
            IsEssential = true
        });
    }

    private async Task ApiPairRequestAsync(HttpContext ctx)
    {
        string? code = ctx.Request.Query["code"].FirstOrDefault();
        string? deviceName = ctx.Request.Query["deviceName"].FirstOrDefault();
        string body;
        try
        {
            body = await ReadBodyLimitedAsync(ctx, 8192);
        }
        catch (InvalidDataException)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status413PayloadTooLarge, "Запрос подключения слишком большой");
            return;
        }
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (root.TryGetProperty("code", out var codeProp) && codeProp.ValueKind == JsonValueKind.String)
                        code = codeProp.GetString();
                    if (root.TryGetProperty("deviceName", out var nameProp) && nameProp.ValueKind == JsonValueKind.String)
                        deviceName = nameProp.GetString();
                }
            }
            catch (JsonException)
            {
                await WriteJsonErrorAsync(ctx, StatusCodes.Status400BadRequest, "Некорректный запрос подключения");
                return;
            }
        }

        var kind = string.IsNullOrWhiteSpace(code) ? "manual" : "qr";
        var request = CreatePairingRequest(code, ctx.Request.Headers.UserAgent.ToString(), RemoteIp(ctx), deviceName, kind);
        if (request is null)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status410Gone,
                "QR-код просрочен или уже использован. Обнови его на ПК и отсканируй заново");
            return;
        }
        var status = GetPairingRequestStatus(request.Id, request.Secret);
        if (status is null)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status500InternalServerError, "Не удалось создать запрос подключения");
            return;
        }
        if (status.Status == "approved" && status.Token is not null)
        {
            await WriteJsonAsync(ctx, 200, new
            {
                status = "approved", token = status.Token, deviceId = status.DeviceId,
                pcName = PcName, expiresAt = status.ExpiresAt
            });
        }
        else
        {
            await WriteJsonAsync(ctx, 200, new
            {
                status = status.Status, requestId = request.Id, secret = request.Secret,
                pcName = PcName, expiresAt = status.ExpiresAt, confirmPairing = request.State == "pending"
            });
        }
    }

    private async Task ApiPairStatusAsync(HttpContext ctx)
    {
        var status = GetPairingRequestStatus(ctx.Request.Query["id"].ToString(), ctx.Request.Query["secret"].ToString());
        if (status is null)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status404NotFound, "Запрос на подключение не найден или устарел");
            return;
        }
        await WriteJsonAsync(ctx, 200, new
        {
            status = status.Status, token = status.Token, deviceId = status.DeviceId,
            expiresAt = status.ExpiresAt
        });
    }

    private static async Task<string> ReadBodyLimitedAsync(HttpContext ctx, int maxChars)
    {
        if (ctx.Request.ContentLength is > 32768) throw new InvalidDataException("Body too large");
        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024, leaveOpen: true);
        var buffer = new char[maxChars + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(total, buffer.Length - total));
            if (read == 0) break;
            total += read;
        }
        if (total > maxChars) throw new InvalidDataException("Body too large");
        return new string(buffer, 0, total);
    }

    private static async Task<string?> ReadEmbeddedTextAsync(string path)
    {
        await using var stream = OpenEmbedded(path);
        if (stream is null) return null;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private static async Task WriteHtmlAsync(HttpContext ctx, int status, string html)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        await ctx.Response.WriteAsync(html, ctx.RequestAborted);
    }

    private async Task HandoffAsync(HttpContext ctx, string token)
    {
        var result = RedeemHandoff(token);
        if (result is null)
        {
            AppLog.Info("Browser handoff link rejected");
            await ServeEmbeddedAsync(ctx, "wwwroot/pair-expired.html", "text/html; charset=utf-8",
                StatusCodes.Status410Gone);
            return;
        }

        ctx.Response.Cookies.Append(SessionCookieName, result.RawToken, new CookieOptions
        {
            HttpOnly = true,
            // Chrome is launched from another app via intent://, so the first navigation is
            // cross-site. Strict would be dropped on the 303 → "/" right after redemption.
            SameSite = SameSiteMode.Lax,
            Secure = false,
            Path = "/",
            MaxAge = TimeSpan.FromDays(365),
            IsEssential = true
        });
        ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
        ctx.Response.Headers.Location = "/";
        AppLog.Info("Browser handoff completed");
        Notify();
    }

    // ---------------------------------------------------------------------
    // Authenticated API endpoints
    // ---------------------------------------------------------------------

    private async Task<StoredDevice?> RequireDeviceAsync(HttpContext ctx)
    {
        var device = Authenticate(ctx);
        if (device is null)
        {
            await WriteJsonErrorAsync(ctx, StatusCodes.Status401Unauthorized,
                "Нужен доступ. Отсканируйте QR-код на компьютере");
        }
        return device;
    }

    private static bool HasClientHeader(HttpContext ctx)
    {
        return string.Equals(ctx.Request.Headers["X-LocalDrop-Client"].ToString(), "web", StringComparison.Ordinal);
    }

    private async Task ApiStateAsync(HttpContext ctx)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        await WriteJsonAsync(ctx, 200, GetPhoneState(device));
    }

    private async Task ApiEventsAsync(HttpContext ctx)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        await StreamEventsAsync(ctx, device);
    }

    private async Task ApiUploadAsync(HttpContext ctx)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        if (!HasClientHeader(ctx))
        {
            await WriteJsonErrorAsync(ctx, 403, "Запрос отклонён");
            return;
        }
        await UploadFileAsync(ctx, device, ctx.Request.Query["id"], ctx.Request.Query["name"]);
    }

    private async Task ApiUploadTextAsync(HttpContext ctx)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        if (!HasClientHeader(ctx))
        {
            await WriteJsonErrorAsync(ctx, 403, "Запрос отклонён");
            return;
        }
        await UploadTextAsync(ctx, device, ctx.Request.Query["id"], ctx.Request.Query["title"]);
    }

    private async Task ApiCreateHandoffAsync(HttpContext ctx)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        if (!HasClientHeader(ctx))
        {
            await WriteJsonErrorAsync(ctx, 403, "Запрос отклонён");
            return;
        }
        var handoff = CreateHandoff(device.Id);
        AppLog.Info("Browser handoff token issued");
        await WriteJsonAsync(ctx, 200, new
        {
            path = "/handoff/" + handoff.Token,
            expiresAt = handoff.ExpiresAt
        });
    }

    private async Task ApiCancelTransferAsync(HttpContext ctx, string id)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        if (!HasClientHeader(ctx))
        {
            await WriteJsonErrorAsync(ctx, 403, "Запрос отклонён");
            return;
        }
        if (CancelTransfer(id, device.Id))
        {
            await WriteJsonAsync(ctx, 200, new { ok = true });
        }
        else
        {
            await WriteJsonErrorAsync(ctx, 404, "Передача уже завершена");
        }
    }

    private async Task ApiDisconnectAsync(HttpContext ctx)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        if (!HasClientHeader(ctx))
        {
            await WriteJsonErrorAsync(ctx, 403, "Запрос отклонён");
            return;
        }
        // The phone asked to be disconnected: forget it on the PC too, so the device list
        // doesn't keep a stale paired phone after "Отключиться от ПК" on the phone.
        var ok = RevokeDevice(device.Id);
        if (ok) AppLog.Info($"Device disconnected from phone: {device.Name}");
        await WriteJsonAsync(ctx, 200, new { ok });
    }

    private async Task ApiDownloadItemAsync(HttpContext ctx, string id)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        var inline = ctx.Request.Query["inline"].ToString() == "1";
        await DownloadItemAsync(ctx, device, id, inline);
    }

    private async Task ApiTextPreviewAsync(HttpContext ctx, string id)
    {
        var device = await RequireDeviceAsync(ctx);
        if (device is null) return;
        await SendTextPreviewAsync(ctx, device, id);
    }

    // ---------------------------------------------------------------------
    // Server-Sent Events
    // ---------------------------------------------------------------------

    private async Task StreamEventsAsync(HttpContext ctx, StoredDevice device)
    {
        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache, no-transform";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";

        var client = new SseClient { DeviceId = device.Id };
        var clientId = Guid.NewGuid();
        _sseClients[clientId] = client;
        Notify();

        try
        {
            await ctx.Response.WriteAsync("retry: 1500\n\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);

            while (!ctx.RequestAborted.IsCancellationRequested)
            {
                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                waitCts.CancelAfter(TimeSpan.FromSeconds(15));
                bool hasData;
                try
                {
                    hasData = await client.Channel.Reader.WaitToReadAsync(waitCts.Token);
                }
                catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested)
                {
                    await ctx.Response.WriteAsync(": ping\n\n", ctx.RequestAborted);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                    continue;
                }

                if (!hasData) break;
                while (client.Channel.Reader.TryRead(out _)) { /* coalesce */ }
                await ctx.Response.WriteAsync("event: changed\ndata: {}\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
        catch (OperationCanceledException)
        {
            // Browser tab closed or the client went away.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Connection dropped.
        }
        finally
        {
            _sseClients.TryRemove(clientId, out _);
            Notify();
        }
    }

    // ---------------------------------------------------------------------
    // Embedded web assets
    // ---------------------------------------------------------------------

    private async Task ServeAssetAsync(HttpContext ctx, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) { await NotFound(ctx); return; }
        var clean = path.Replace('\\', '/').TrimStart('/');
        if (clean.Contains("..", StringComparison.Ordinal)) { await NotFound(ctx); return; }

        var ext = Path.GetExtension(clean).ToLowerInvariant();
        var contentType = ext switch
        {
            ".css" => "text/css; charset=utf-8",
            ".js" => "application/javascript; charset=utf-8",
            ".svg" => "image/svg+xml; charset=utf-8",
            ".png" => "image/png",
            ".ico" => "image/x-icon",
            ".woff2" => "font/woff2",
            ".txt" => "text/plain; charset=utf-8",
            ".html" => "text/html; charset=utf-8",
            _ => "application/octet-stream"
        };
        await ServeEmbeddedAsync(ctx, "wwwroot/assets/" + clean, contentType);
    }

    private static Stream? OpenEmbedded(string path)
    {
        var desired = path.Replace('\\', '/').TrimStart('/');
        var assembly = typeof(LocalDropHost).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var normalized = name.Replace('\\', '/');
            if (normalized == desired || normalized.EndsWith("/" + desired, StringComparison.Ordinal) ||
                normalized == desired.Replace("/", "."))
            {
                return assembly.GetManifestResourceStream(name);
            }
        }
        return null;
    }

    private async Task ServeEmbeddedAsync(HttpContext ctx, string resourcePath, string contentType, int status = 200)
    {
        await using var stream = OpenEmbedded(resourcePath);
        if (stream is null)
        {
            AppLog.Error($"Embedded resource not found: {resourcePath}");
            await NotFound(ctx);
            return;
        }
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = contentType;
        ctx.Response.ContentLength = stream.Length;
        if (HttpMethods.IsHead(ctx.Request.Method)) return;
        await stream.CopyToAsync(ctx.Response.Body, 64 * 1024, ctx.RequestAborted);
    }

    private static async Task NotFound(HttpContext ctx)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = StatusCodes.Status404NotFound;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        await ctx.Response.WriteAsync("Не найдено");
    }

    private static async Task WriteJsonAsync(HttpContext ctx, int status, object value)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(value, HttpJsonOptions), ctx.RequestAborted);
    }

    private static async Task WriteJsonErrorAsync(HttpContext ctx, int status, string message)
    {
        if (ctx.Response.HasStarted) return;
        await WriteJsonAsync(ctx, status, new { error = message });
    }
}
