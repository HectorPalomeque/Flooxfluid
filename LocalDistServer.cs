using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Flooxfluid;

internal sealed class LocalDistServer : IAsyncDisposable
{
    private readonly string rootDirectory;
    private readonly WindowsMediaSessionService media;
    private readonly HttpListener listener = new();
    private CancellationTokenSource? cancellation;
    private Task? loopTask;
    private string? lastLoggedSnapshotSignature;

    public string BaseUrl { get; private set; } = "";

    public LocalDistServer(string rootDirectory, WindowsMediaSessionService media)
    {
        this.rootDirectory = Path.GetFullPath(rootDirectory);
        this.media = media;
    }

    public Task StartAsync()
    {
        int port = GetFreeTcpPort();
        BaseUrl = $"http://127.0.0.1:{port}/";
        listener.Prefixes.Add(BaseUrl);
        listener.Start();
        DebugLog.Write("HTTP", $"Listener started {BaseUrl}; root={rootDirectory}");

        cancellation = new CancellationTokenSource();
        loopTask = Task.Run(() => ServeLoopAsync(cancellation.Token));
        return Task.CompletedTask;
    }

    private async Task ServeLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var context = await listener.GetContextAsync();
                _ = Task.Run(() => HandleAsync(context), token);
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            string path = Uri.UnescapeDataString(context.Request.Url?.AbsolutePath ?? "/");

            if (!path.Equals("/api/now-playing", StringComparison.OrdinalIgnoreCase))
                DebugLog.Write("HTTP", $"{context.Request.HttpMethod} {path}");

            if (path.Equals("/api/now-playing", StringComparison.OrdinalIgnoreCase))
            {
                await HandleNowPlayingAsync(context);
                return;
            }

            if (path == "/") path = "/index.html";

            string relative = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string full = Path.GetFullPath(Path.Combine(rootDirectory, relative));
            string root = rootDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = 403;
                context.Response.Close();
                return;
            }

            if (!File.Exists(full))
            {
                context.Response.StatusCode = 404;
                context.Response.Close();
                return;
            }

            byte[] bytes = await File.ReadAllBytesAsync(full);
            context.Response.ContentType = ContentType(full);
            context.Response.ContentLength64 = bytes.Length;
            context.Response.Headers["Cache-Control"] = "no-store";
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        }
        catch (Exception ex)
        {
            DebugLog.Exception("HTTP.Handle", ex);
            try { context.Response.StatusCode = 500; context.Response.Close(); } catch { }
        }
    }

    private async Task HandleNowPlayingAsync(HttpListenerContext context)
    {
        MediaSnapshot snapshot = await media.GetSnapshotAsync();

        string signature = string.Join("|",
            snapshot.HasMedia,
            snapshot.ContentItemIdentifier,
            snapshot.HasArtwork,
            snapshot.ArtworkBytes?.Length ?? 0,
            snapshot.ArtworkMimeType ?? "",
            snapshot.ArtworkFingerprint ?? "",
            snapshot.IsPlaying,
            snapshot.Error ?? "");

        if (!string.Equals(signature, lastLoggedSnapshotSignature, StringComparison.Ordinal))
        {
            lastLoggedSnapshotSignature = signature;
            DebugLog.Write("API",
                $"snapshot hasMedia={snapshot.HasMedia}, title=\"{snapshot.Title}\", artist=\"{snapshot.Artist}\", " +
                $"playing={snapshot.IsPlaying}, elapsed={snapshot.ElapsedTime:F2}/{snapshot.Duration:F2}, " +
                $"artwork={snapshot.HasArtwork}, bytes={snapshot.ArtworkBytes?.Length ?? 0}, mime={snapshot.ArtworkMimeType ?? "<none>"}, " +
                $"artHash={snapshot.ArtworkFingerprint ?? "<none>"}, " +
                $"key=\"{snapshot.ContentItemIdentifier}\", error={snapshot.Error ?? "<none>"}");
        }

        // Shape intentionally matches the existing supplied now-playing.js contract.
        string? artworkData = snapshot.HasArtwork
            ? Convert.ToBase64String(snapshot.ArtworkBytes!)
            : null;

        var response = new
        {
            title = snapshot.HasMedia ? snapshot.Title : "No media",
            artist = snapshot.HasMedia ? snapshot.Artist : "",
            album = snapshot.HasMedia ? snapshot.Album : "",
            elapsedTimeNow = snapshot.ElapsedTime,
            duration = snapshot.Duration,
            playbackRate = snapshot.PlaybackRate,
            isPlaying = snapshot.IsPlaying,
            playbackState = snapshot.PlaybackState,
            contentItemIdentifier = snapshot.ContentItemIdentifier,
            artworkData,
            artworkMimeType = snapshot.ArtworkMimeType,
            artworkFingerprint = snapshot.ArtworkFingerprint,
            sourceAppUserModelId = snapshot.SourceAppUserModelId,
            mediaAccessError = snapshot.Error
        };

        byte[] json = JsonSerializer.SerializeToUtf8Bytes(response);
        context.Response.ContentType = "application/json; charset=utf-8";
        context.Response.ContentLength64 = json.Length;
        context.Response.Headers["Cache-Control"] = "no-store";
        // Same-origin only: other web pages cannot read local media data.
        await context.Response.OutputStream.WriteAsync(json);
        context.Response.Close();
    }

    private static string ContentType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".html" => "text/html; charset=utf-8",
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".wasm" => "application/wasm",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            ".json" => "application/json; charset=utf-8",
            ".woff" => "font/woff",
            ".woff2" => "font/woff2",
            ".ttf" => "font/ttf",
            ".ico" => "image/x-icon",
            _ => "application/octet-stream"
        };

    private static int GetFreeTcpPort()
    {
        using var s = new TcpListener(IPAddress.Loopback, 0);
        s.Start();
        return ((IPEndPoint)s.LocalEndpoint).Port;
    }

    public async ValueTask DisposeAsync()
    {
        try { cancellation?.Cancel(); listener.Stop(); } catch { }
        if (loopTask is not null)
        {
            try { await loopTask; } catch { }
        }
        try { listener.Close(); } catch { }
        DebugLog.Write("HTTP", $"Listener disposed {BaseUrl}");
        cancellation?.Dispose();
        cancellation = null;
        loopTask = null;
    }
}
