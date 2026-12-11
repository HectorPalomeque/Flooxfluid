using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Flooxfluid;

internal sealed class WindowsMediaSessionService : IAsyncDisposable
{
    private readonly SemaphoreSlim refreshGate = new(1, 1);
    private readonly object stateGate = new();
    private readonly MediaSelectionPolicy policy;
    public WindowsMediaSessionService(AppSettings settings) => policy = new(settings);

    private GlobalSystemMediaTransportControlsSessionManager? manager;
    private GlobalSystemMediaTransportControlsSession? currentSession;
    private MediaSnapshot snapshot = MediaSnapshot.Empty();
    private string? lastTrackKey;
    private string? artworkTrackIdentity;
    private bool artworkRefreshPending;
    private long artworkRefreshDeadlineTick;
    private long nextArtworkRefreshTick;
    private int artworkRefreshAttempt;

    private const int ArtworkRefreshWindowMs = 12000;
    private const int ArtworkRefreshIntervalMs = 650;
    private bool initialized;
    private string? lastError;
    private long lastRefreshTick;

    // Native timeline clock. Windows' Position is a snapshot valid at
    // TimelineProperties.LastUpdatedTime; it can remain unchanged for several
    // seconds. We therefore keep our own monotonic playback clock and only use
    // Windows timeline samples to establish or correct that clock.
    private bool clockInitialized;
    private string? clockTrackKey;
    private bool clockPlaying;
    private double clockPosition;
    private double clockRate;
    private double clockDuration;
    private long clockAnchorTick;

    public string? LastError
    {
        get { lock (stateGate) return lastError; }
    }

    public async Task InitializeAsync()
    {
        if (initialized)
            return;

        try
        {
            DebugLog.Write("Media", "Requesting GlobalSystemMediaTransportControlsSessionManager");
            manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            initialized = true;
            DebugLog.Write("Media", "GSMTC session manager initialized");
            await RefreshAsync(force: true);
        }
        catch (Exception ex)
        {
            SetError(ex);
            Debug.WriteLine($"[Flooxfluid] Windows media initialization failed: {ex}");
            DebugLog.Exception("Media.Initialize", ex);
        }
    }

    public async Task<MediaSnapshot> GetSnapshotAsync()
    {
        if (!initialized)
            await InitializeAsync();

        // The browser polls at 750 ms. Keep native refresh at roughly the same cadence
        // so multiple displays do not all issue independent WinRT queries.
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref lastRefreshTick) >= 500)
            await RefreshAsync(force: false);

        lock (stateGate)
            return snapshot;
    }

    private async Task RefreshAsync(bool force)
    {
        if (!force && Environment.TickCount64 - Interlocked.Read(ref lastRefreshTick) < 500)
            return;

        if (!await refreshGate.WaitAsync(0))
            return;

        try
        {
            Interlocked.Exchange(ref lastRefreshTick, Environment.TickCount64);

            if (manager is null)
                return;

            var systemCurrent = manager.GetCurrentSession();
            var sessions = manager.GetSessions().ToList();
            if (systemCurrent is not null && !sessions.Contains(systemCurrent)) sessions.Add(systemCurrent);
            var candidates = new List<MediaCandidate<GlobalSystemMediaTransportControlsSession>>();
            var playbackBySession = new Dictionary<GlobalSystemMediaTransportControlsSession, GlobalSystemMediaTransportControlsSessionPlaybackInfo>();
            foreach (var candidate in sessions)
            {
                try
                {
                    var info = candidate.GetPlaybackInfo();
                    if (info?.PlaybackStatus is not (
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing or
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)) continue;
                    candidates.Add(new(candidate, candidate.SourceAppUserModelId ?? "",
                        info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                        Equals(candidate, systemCurrent), Equals(candidate, currentSession)));
                    playbackBySession[candidate] = info;
                }
                catch (Exception e) { DebugLog.Write("Media", $"Playback candidate unavailable: {e.GetType().Name}"); }
            }

            GlobalSystemMediaTransportControlsSession? session = null;
            GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
            GlobalSystemMediaTransportControlsSessionTimelineProperties? timeline = null;
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? playback = null;
            foreach (var candidate in policy.Order(candidates))
            {
                try
                {
                    var metadata = await candidate.Session.TryGetMediaPropertiesAsync();
                    if (metadata is null || string.IsNullOrWhiteSpace(metadata.Title)) continue;
                    timeline = candidate.Session.GetTimelineProperties();
                    playback = playbackBySession[candidate.Session];
                    session = candidate.Session;
                    props = metadata;
                    break;
                }
                catch (Exception e) { DebugLog.Write("Media", $"Metadata candidate unavailable: {e.GetType().Name}"); }
            }
            if (session is null || props is null || timeline is null || playback is null)
            {
                ResetNativeClock();
                SetSnapshot(MediaSnapshot.Empty());
                lastTrackKey = null;
                ResetArtworkRefresh();
                currentSession = null;
                return;
            }

            bool sourceChanged = currentSession is null ||
                !string.Equals(currentSession.SourceAppUserModelId, session.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase) ||
                (!Equals(currentSession, session) && candidates.Count(c =>
                    string.Equals(c.Source, session.SourceAppUserModelId, StringComparison.OrdinalIgnoreCase)) > 1);
            currentSession = session;
            if (sourceChanged)
            {
                ResetNativeClock();
                ResetArtworkRefresh();
            }
            var status = playback.PlaybackStatus;
            double duration = Math.Max(0, (timeline.EndTime - timeline.StartTime).TotalSeconds);
            double rate = playback.PlaybackRate ?? 0;
            if (!double.IsFinite(rate) || rate <= 0)
                rate = status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing ? 1 : 0;

            string title = props.Title ?? "";
            string artist = props.Artist ?? "";
            string album = props.AlbumTitle ?? "";
            string key = BuildTrackKey(session.SourceAppUserModelId, title, artist, album);
            bool diagnosticTrackChanged = !string.Equals(key, lastTrackKey, StringComparison.Ordinal);
            if (diagnosticTrackChanged)
                DebugLog.Write("Media", $"New track title=\"{title}\", artist=\"{artist}\", album=\"{album}\", status={status}, source={session.SourceAppUserModelId}, key=\"{key}\"");
            lastTrackKey = key;

            // Windows/GSMTC often updates title/artist before the Thumbnail reference.
            // Track artwork refresh separately from metadata so a newly detected song
            // cannot permanently inherit the previous song's cached cover. Album is
            // intentionally excluded because players such as YouTube Music often fill
            // AlbumTitle a poll or two after title/artist.
            string newArtworkIdentity = BuildArtworkIdentity(
                session.SourceAppUserModelId, title, artist);
            long artworkNowTick = Environment.TickCount64;
            bool artworkIdentityChanged = !string.Equals(
                newArtworkIdentity, artworkTrackIdentity, StringComparison.Ordinal);

            if (artworkIdentityChanged)
            {
                artworkTrackIdentity = newArtworkIdentity;
                artworkRefreshPending = true;
                artworkRefreshDeadlineTick = artworkNowTick + ArtworkRefreshWindowMs;
                nextArtworkRefreshTick = 0;
                artworkRefreshAttempt = 0;
                DebugLog.Write("Media",
                    $"Artwork refresh window started identity=\"{newArtworkIdentity}\", " +
                    $"windowMs={ArtworkRefreshWindowMs}");
            }

            long nowTick = Stopwatch.GetTimestamp();
            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

            // Position is valid as of LastUpdatedTime. Project that snapshot to
            // "now" before comparing it with our monotonic clock. Without this,
            // Windows can return the same Position for ~10 seconds, after which
            // the browser sees a large backward jump and oscillates.
            double projectedWindowsPosition = Math.Max(0, timeline.Position.TotalSeconds);

            if (status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            {
                double ageSeconds =
                    (nowUtc - timeline.LastUpdatedTime).TotalSeconds;

                // Guard against an invalid/stale system timestamp. A normal
                // Windows media timeline sample should be close to real time,
                // but we allow a larger window because some players update the
                // timeline infrequently.
                ageSeconds = Math.Clamp(ageSeconds, 0, 30);

                projectedWindowsPosition += ageSeconds * rate;
            }

            if (duration > 0)
                projectedWindowsPosition = Math.Min(projectedWindowsPosition, duration);

            UpdateNativeClock(
                trackKey: key,
                playing: status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
                reportedPosition: projectedWindowsPosition,
                duration: duration,
                rate: rate,
                nowTick: nowTick);

            double elapsed;
            bool effectivePlaying;
            double effectiveRate;

            lock (stateGate)
            {
                elapsed = GetClockPositionLocked(nowTick);
                effectivePlaying = clockPlaying;
                effectiveRate = clockRate;
            }

            MediaSnapshot old;
            lock (stateGate) old = sourceChanged ? MediaSnapshot.Empty() : snapshot;

            // Keep the last accepted artwork visible while GSMTC catches up.
            // On a track change, Thumbnail may still point to the previous cover for
            // several polls even though title/artist are already new. During a short
            // retry window we repeatedly re-open the thumbnail and only publish it
            // once its bytes differ from the previous accepted cover.
            byte[]? artworkBytes = old.ArtworkBytes;
            string? artworkMime = old.ArtworkMimeType;
            string? artworkFingerprint = old.ArtworkFingerprint;

            artworkNowTick = Environment.TickCount64;
            bool retryExpired = artworkRefreshPending &&
                artworkNowTick >= artworkRefreshDeadlineTick;
            bool shouldReadArtwork =
                !old.HasArtwork ||
                (artworkRefreshPending && artworkNowTick >= nextArtworkRefreshTick);

            if (shouldReadArtwork)
            {
                byte[]? candidateBytes = null;
                string? candidateMime = null;

                try
                {
                    if (props.Thumbnail is not null)
                    {
                        artworkRefreshAttempt++;
                        DebugLog.Write("Media",
                            $"Reading artwork attempt={artworkRefreshAttempt}, " +
                            $"identity=\"{newArtworkIdentity}\", key=\"{key}\"");

                        var readStream = await props.Thumbnail.OpenReadAsync();
                        candidateMime = TryGetContentType(readStream);
                        candidateBytes = await ReadAllAsync(readStream);

                        string candidateFingerprint = ComputeArtworkFingerprint(candidateBytes);
                        string previousFingerprint = old.ArtworkFingerprint ?? "<none>";
                        DebugLog.Write("Media",
                            $"Artwork candidate bytes={candidateBytes?.Length ?? 0}, " +
                            $"mime={candidateMime ?? "<none>"}, hash={candidateFingerprint}, " +
                            $"previousHash={previousFingerprint}");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Flooxfluid] Artwork read failed: {ex.Message}");
                    DebugLog.Exception("Media.ArtworkRead", ex);
                }

                bool candidateValid = candidateBytes is { Length: > 0 };
                bool candidateChanged = candidateValid &&
                    !ArtworkEquals(candidateBytes, old.ArtworkBytes);

                if (candidateValid &&
                    (!old.HasArtwork || candidateChanged || retryExpired))
                {
                    artworkBytes = candidateBytes;
                    artworkMime = candidateMime;
                    artworkFingerprint = ComputeArtworkFingerprint(candidateBytes);
                    artworkRefreshPending = false;
                    DebugLog.Write("Media",
                        $"Artwork accepted attempt={artworkRefreshAttempt}, " +
                        $"changed={candidateChanged}, retryExpired={retryExpired}, " +
                        $"hash={artworkFingerprint}");
                }
                else if (artworkRefreshPending)
                {
                    nextArtworkRefreshTick = artworkNowTick + ArtworkRefreshIntervalMs;
                    DebugLog.Write("Media",
                        $"Artwork candidate still matches previous cover; retrying in " +
                        $"{ArtworkRefreshIntervalMs} ms (attempt={artworkRefreshAttempt})");
                }
            }

            SetSnapshot(new MediaSnapshot(
                HasMedia: true,
                Title: title,
                Artist: artist,
                Album: album,
                ElapsedTime: elapsed,
                Duration: duration,
                PlaybackRate: effectiveRate,
                IsPlaying: effectivePlaying,
                PlaybackState: effectivePlaying ? "playing" : "paused",
                ContentItemIdentifier: key,
                ArtworkBytes: artworkBytes,
                ArtworkMimeType: artworkMime,
                ArtworkFingerprint: artworkFingerprint,
                SourceAppUserModelId: session.SourceAppUserModelId,
                Error: LastError));
        }
        catch (Exception ex)
        {
            SetError(ex);
            Debug.WriteLine($"[Flooxfluid] Media refresh failed: {ex}");
            DebugLog.Exception("Media.Refresh", ex);
        }
        finally
        {
            refreshGate.Release();
        }
    }

    private static string BuildTrackKey(string? sourceApp, string title, string artist, string album) =>
        string.Join("|", sourceApp ?? "", title, artist, album);

    private static string BuildArtworkIdentity(string? sourceApp, string title, string artist) =>
        string.Join("|", sourceApp ?? "", title, artist);

    private static bool ArtworkEquals(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        if (a is null || b is null || a.Length != b.Length)
            return false;
        return a.AsSpan().SequenceEqual(b);
    }

    private static string ComputeArtworkFingerprint(byte[]? bytes)
    {
        if (bytes is not { Length: > 0 })
            return "<none>";

        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private void ResetArtworkRefresh()
    {
        artworkTrackIdentity = null;
        artworkRefreshPending = false;
        artworkRefreshDeadlineTick = 0;
        nextArtworkRefreshTick = 0;
        artworkRefreshAttempt = 0;
    }

    private static async Task<byte[]> ReadAllAsync(IRandomAccessStream stream)
    {
        if (stream.Size <= 0 || stream.Size > 16 * 1024 * 1024)
            return Array.Empty<byte>();

        uint length = checked((uint)stream.Size);
        var reader = new DataReader(stream.GetInputStreamAt(0));
        try
        {
            await reader.LoadAsync(length);
            byte[] bytes = new byte[length];
            reader.ReadBytes(bytes);
            return bytes;
        }
        finally
        {
            reader.Dispose();
            stream.Dispose();
        }
    }

    private static string? TryGetContentType(IRandomAccessStream stream)
    {
        try
        {
            if (stream is IRandomAccessStreamWithContentType withContent)
                return string.IsNullOrWhiteSpace(withContent.ContentType) ? null : withContent.ContentType;
        }
        catch { }

        return null;
    }

    private void UpdateNativeClock(
        string trackKey,
        bool playing,
        double reportedPosition,
        double duration,
        double rate,
        long nowTick)
    {
        lock (stateGate)
        {
            double localPosition = clockInitialized
                ? GetClockPositionLocked(nowTick)
                : 0;

            bool sameTrack = string.Equals(
                clockTrackKey, trackKey, StringComparison.Ordinal);

            if (!clockInitialized || !sameTrack)
            {
                clockInitialized = true;
                clockTrackKey = trackKey;
                clockPosition = reportedPosition;
                clockRate = playing ? Math.Max(rate, 0) : 0;
                clockPlaying = playing;
                clockDuration = duration;
                clockAnchorTick = nowTick;
                return;
            }

            if (playing && clockPlaying)
            {
                // Normal playback: preserve the local monotonic clock. A
                // sufficiently large discrepancy is treated as a real seek.
                if (Math.Abs(reportedPosition - localPosition) > 2.0)
                    localPosition = reportedPosition;

                clockPosition = localPosition;
                clockRate = Math.Max(rate, 0);
                clockPlaying = true;
            }
            else if (!playing && clockPlaying)
            {
                // Pause transition: freeze the position we already tracked.
                // Only accept the Windows sample when it clearly indicates a
                // seek/position change.
                if (Math.Abs(reportedPosition - localPosition) > 2.0)
                    localPosition = reportedPosition;

                clockPosition = localPosition;
                clockRate = 0;
                clockPlaying = false;
            }
            else if (playing && !clockPlaying)
            {
                // Resume: retain the frozen position unless Windows reports a
                // meaningful seek while paused.
                if (Math.Abs(reportedPosition - localPosition) > 2.0)
                    localPosition = reportedPosition;

                clockPosition = localPosition;
                clockRate = Math.Max(rate, 0);
                clockPlaying = true;
            }
            else
            {
                // Paused-to-paused: remain frozen unless an explicit seek is
                // reflected by a large position difference.
                if (Math.Abs(reportedPosition - localPosition) > 2.0)
                    localPosition = reportedPosition;

                clockPosition = localPosition;
                clockRate = 0;
                clockPlaying = false;
            }

            clockDuration = duration;
            clockAnchorTick = nowTick;

            if (clockDuration > 0)
                clockPosition = Math.Min(clockPosition, clockDuration);
            clockPosition = Math.Max(clockPosition, 0);
        }
    }

    private double GetClockPositionLocked(long nowTick)
    {
        if (!clockInitialized)
            return 0;

        double elapsed = clockPosition;

        if (clockPlaying && clockRate > 0)
        {
            double deltaSeconds =
                (nowTick - clockAnchorTick) / (double)Stopwatch.Frequency;
            deltaSeconds = Math.Clamp(deltaSeconds, 0, 30);
            elapsed += deltaSeconds * clockRate;
        }

        if (clockDuration > 0)
            elapsed = Math.Min(elapsed, clockDuration);

        return Math.Max(elapsed, 0);
    }

    private void ResetNativeClock()
    {
        lock (stateGate)
        {
            clockInitialized = false;
            clockTrackKey = null;
            clockPlaying = false;
            clockPosition = 0;
            clockRate = 0;
            clockDuration = 0;
            clockAnchorTick = 0;
        }
    }

    private void SetSnapshot(MediaSnapshot value)
    {
        lock (stateGate)
            snapshot = value;
    }

    private void SetError(Exception ex)
    {
        lock (stateGate)
            lastError = $"{ex.GetType().Name}: {ex.Message}";
    }

    public async ValueTask DisposeAsync()
    {
        refreshGate.Dispose();
        await Task.CompletedTask;
    }
}

internal sealed record MediaSnapshot(
    bool HasMedia,
    string Title,
    string Artist,
    string Album,
    double ElapsedTime,
    double Duration,
    double PlaybackRate,
    bool IsPlaying,
    string PlaybackState,
    string ContentItemIdentifier,
    byte[]? ArtworkBytes,
    string? ArtworkMimeType,
    string? ArtworkFingerprint,
    string? SourceAppUserModelId,
    string? Error)
{
    public bool HasArtwork => ArtworkBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(ArtworkMimeType);

    public static MediaSnapshot Empty() => new(
        false, "", "", "", 0, 0, 0, false, "stopped", "", null, null, null, null, null);
}
