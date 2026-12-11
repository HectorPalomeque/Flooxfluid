
(() => {
  'use strict';

  const API_URL = '/api/now-playing';
  const POLL_MS = 750;
  const RENDER_MS = 50;
  const SEEK_THRESHOLD_SECONDS = 2.0;

  console.log('[FLOOX-DIAG][NowPlaying] script loaded');

  const state = {
    lastTrackKey: null,
    elapsed: 0,
    duration: 0,
    playbackRate: 0,
    sampleAt: 0,
    artworkKey: null,
    artworkSrc: null,
    artworkFingerprint: null,
    requestInFlight: false,
    dynamicArtworkAvailable: null
  };

  const root = document.createElement('div');
  root.id = 'flooxfluid-now-playing';
  root.innerHTML = `
    <div class="floox-card" aria-hidden="true">
      <div class="floox-art-wrap">
        <img class="floox-art" alt="">
        <div class="floox-art-placeholder">♪</div>
      </div>
      <div class="floox-main">
        <div class="floox-title">No media</div>
        <div class="floox-artist"></div>
        <div class="floox-album"></div>
        <div class="floox-progress">
          <div class="floox-progress-fill"></div>
        </div>
        <div class="floox-times">
          <span class="floox-elapsed">0:00</span>
          <span class="floox-duration">0:00</span>
        </div>
      </div>
    </div>
  `;

  const els = {
    art: root.querySelector('.floox-art'),
    placeholder: root.querySelector('.floox-art-placeholder'),
    title: root.querySelector('.floox-title'),
    artist: root.querySelector('.floox-artist'),
    album: root.querySelector('.floox-album'),
    fill: root.querySelector('.floox-progress-fill'),
    elapsed: root.querySelector('.floox-elapsed'),
    duration: root.querySelector('.floox-duration')
  };

  document.body.appendChild(root);
  root.hidden = true;
  const hostSettings = window.__flooxfluidWindowsSettings || {};
  root.classList.add('floox-size-' + (hostSettings.widgetSize || 'Small').toLowerCase());
  root.classList.toggle('floox-hide-progress', hostSettings.showProgressBar === false);
  const mediaFilter = new Set((hostSettings.mediaFilterApps || []).map(id => id.trim().toLowerCase()));
  function widgetSourceAllowed(source) {
    const matched = mediaFilter.has((source || '').trim().toLowerCase());
    return hostSettings.mediaFilterMode === 'Block list' ? !matched :
           hostSettings.mediaFilterMode === 'Allow list' ? matched : true;
  }

  function clamp(v, min, max) {
    return Math.min(Math.max(v, min), max);
  }

  function formatTime(seconds) {
    if (!Number.isFinite(seconds) || seconds < 0) return '0:00';
    const total = Math.floor(seconds);
    return `${Math.floor(total / 60)}:${String(total % 60).padStart(2, '0')}`;
  }

  function getCurrentElapsed() {
    let current = state.elapsed;

    if (state.playbackRate > 0) {
      current += ((performance.now() - state.sampleAt) / 1000) * state.playbackRate;
    }

    if (state.duration > 0) {
      current = clamp(current, 0, state.duration);
    }

    return Math.max(0, current);
  }

  function trackKey(item) {
    return [
      item?.contentItemIdentifier ?? '',
      item?.title ?? '',
      item?.artist ?? '',
      item?.album ?? ''
    ].join('|');
  }

  function artworkSource(item) {
    const data = item?.artworkData;
    if (!data) return null;
    if (String(data).startsWith('data:')) return data;
    return `data:${item?.artworkMimeType || 'image/jpeg'};base64,${data}`;
  }

  function fallbackArtworkFingerprint(src) {
    // FNV-1a over the data URL. The native host normally supplies a SHA-256
    // based artworkFingerprint, but this keeps the web layer robust if an
    // older host is used.
    let hash = 0x811c9dc5;
    for (let i = 0; i < src.length; i++) {
      hash ^= src.charCodeAt(i);
      hash = Math.imul(hash, 0x01000193);
    }
    return (hash >>> 0).toString(16).padStart(8, '0');
  }

  function artworkFingerprint(item, src) {
    const native = item?.artworkFingerprint;
    if (native) return String(native);
    return src ? fallbackArtworkFingerprint(src) : null;
  }

  function showPlaceholder() {
    els.art.removeAttribute('src');
    els.art.classList.remove('is-visible');
    els.placeholder.classList.add('is-visible');
    state.artworkKey = null;
    state.artworkSrc = null;
    state.artworkFingerprint = null;
  }

  function setArtwork(src, key, fingerprint) {
    if (!src) return false;

    // Artwork lifecycle must be driven by the image bytes, not by the media
    // metadata key. GSMTC can update title/artist before Thumbnail, so a new
    // song may temporarily expose the previous song's cover.
    if (
      fingerprint &&
      fingerprint === state.artworkFingerprint &&
      src === state.artworkSrc
    ) {
      return false;
    }

    console.log('[FLOOX-DIAG][NowPlaying] setArtwork begin', {
      key, fingerprint, srcLength: src.length,
      previousFingerprint: state.artworkFingerprint
    });

    const probe = new Image();
    probe.onload = () => {
      // Ignore an older asynchronous image decode if newer artwork arrived.
      if (state.artworkFingerprint !== fingerprint) return;
      console.log('[FLOOX-DIAG][NowPlaying] artwork image decoded', {
        key, fingerprint, width: probe.naturalWidth, height: probe.naturalHeight
      });
      els.art.src = src;
      els.art.classList.add('is-visible');
      els.placeholder.classList.remove('is-visible');
    };
    probe.onerror = error => {
      console.error('[FLOOX-DIAG][NowPlaying] artwork image decode failed', {
        key, fingerprint, error: String(error)
      });
      if (state.artworkFingerprint === fingerprint) {
        state.artworkKey = null;
        state.artworkSrc = null;
        state.artworkFingerprint = null;
      }
    };

    state.artworkKey = key;
    state.artworkSrc = src;
    state.artworkFingerprint = fingerprint;
    probe.src = src;
    return true;
  }

  function notifyDynamicAlbumArt(src, key) {
    if (!src || !key) return;

    console.log('[FLOOX-DIAG][NowPlaying] notifyDynamicAlbumArt', {
      key,
      srcLength: src.length,
      applyType: typeof window.__flooxfluidApplyDynamicAlbumArtArtwork,
      enableType: typeof window.__flooxfluidEnableDynamicAlbumArt,
      fluxSaveType: typeof window.__flooxfluidFluxSaveImage,
      fluxSetImageModeType: typeof window.__flooxfluidFluxSetImageMode
    });

    // Keep the newest artwork available even when Dynamic Album Art is still
    // starting up. The Dynamic Album Art script consumes this after Flux is
    // ready.
    window.__flooxfluidDynamicAlbumArtPendingArtwork = {
      dataUrl: src,
      artworkKey: key
    };

    const apply = window.__flooxfluidApplyDynamicAlbumArtArtwork;
    if (typeof apply === 'function') {
      try {
        const promise = apply(src, key);
        Promise.resolve(promise).then(
          result => console.log('[FLOOX-DIAG][NowPlaying] Dynamic Album Art apply resolved', { key, result }),
          error => console.error('[FLOOX-DIAG][NowPlaying] Dynamic Album Art apply rejected', { key, error })
        );
      } catch (error) {
        console.error('[FLOOX-DIAG][NowPlaying] Dynamic Album Art apply threw', { key, error });
      }
    } else {
      console.warn('[FLOOX-DIAG][NowPlaying] Dynamic Album Art apply function is not available yet', { key });
    }
  }

  function apply(item) {
    // Keep the previous complete record during transient empty responses.
    if (!item || !item.title) {
      return;
    }

    const key = trackKey(item);
    const incomingElapsed = Math.max(
      Number(item.elapsedTimeNow ?? item.elapsedTime ?? item.elapsed ?? 0) || 0,
      0
    );
    const incomingDuration = Math.max(Number(item.duration ?? 0) || 0, 0);

    const declaredRate = Number(item.playbackRate);
    const playing =
      item.isPlaying === true ||
      item.playing === true ||
      item.playbackState === 'playing';

    const now = performance.now();
    const sameTrack = key === state.lastTrackKey;

    if (!sameTrack) {
      console.log('[FLOOX-DIAG][NowPlaying] track response', {
        key,
        title: item.title,
        artist: item.artist,
        album: item.album,
        isPlaying: playing,
        elapsed: incomingElapsed,
        duration: incomingDuration,
        artworkPresent: Boolean(item.artworkData),
        artworkDataLength: item.artworkData ? String(item.artworkData).length : 0,
        artworkMimeType: item.artworkMimeType || null,
        artworkFingerprint: item.artworkFingerprint || null,
        mediaAccessError: item.mediaAccessError || null
      });
    }

    if (!sameTrack) {
      state.elapsed = incomingElapsed;
    } else if (!playing) {
      // Native side owns the paused position. Use that snapshot directly.
      state.elapsed = incomingElapsed;
    } else {
      // Native side now returns a continuous monotonic position. Only treat a
      // large discontinuity as a seek. Small differences are normal polling
      // jitter and should not cause the progress bar to jump.
      const local = getCurrentElapsed();
      const delta = incomingElapsed - local;

      if (Math.abs(delta) > SEEK_THRESHOLD_SECONDS) {
        state.elapsed = incomingElapsed;
      } else {
        state.elapsed = local;
      }
    }

    state.sampleAt = now;
    state.duration = incomingDuration;
    state.playbackRate =
      playing
        ? (Number.isFinite(declaredRate) && declaredRate > 0 ? declaredRate : 1)
        : 0;

    els.title.textContent = item.title || 'Unknown title';
    els.artist.textContent = item.artist || '';
    els.album.textContent = item.album || '';

    const hasMedia = Boolean(item.title && item.title !== 'No media' &&
      widgetSourceAllowed(item.sourceAppUserModelId));
    const artworkSrc = hasMedia ? artworkSource(item) : null;
    const fingerprint = artworkFingerprint(item, artworkSrc);
    const artworkAvailable = Boolean(artworkSrc && fingerprint);

    root.hidden = hostSettings.showOnThisDisplay === false || !hasMedia;

    if (window.__flooxfluidSetDynamicAlbumArtMediaPresence &&
        state.dynamicArtworkAvailable !== artworkAvailable) {
      state.dynamicArtworkAvailable = artworkAvailable;
      window.__flooxfluidSetDynamicAlbumArtMediaPresence(artworkAvailable);
    }

    if (key !== state.lastTrackKey) {
      state.lastTrackKey = key;
    }

    if (!hasMedia) {
      showPlaceholder();
    } else if (artworkSrc && fingerprint) {
      const changed =
        fingerprint !== state.artworkFingerprint ||
        artworkSrc !== state.artworkSrc;

      if (changed) {
        const accepted = setArtwork(artworkSrc, key, fingerprint);
        if (accepted) {
          // Dynamic Album Art keys by artwork content rather than metadata.
          // This allows a late GSMTC thumbnail refresh for the same track to
          // update Flux, and avoids fake transitions when metadata changes but
          // the cover bytes are still the previous song's image.
          notifyDynamicAlbumArt(
            artworkSrc,
            `artwork:${fingerprint}`
          );
        }
      }
    } else {
      showPlaceholder();
    }

    renderProgress();
  }

  function renderProgress() {
    if (hostSettings.showProgressBar === false) return;
    let current = getCurrentElapsed();

    if (state.duration > 0) {
      els.fill.style.width = `${(current / state.duration) * 100}%`;
    } else {
      els.fill.style.width = '0%';
    }

    els.elapsed.textContent = formatTime(current);
    els.duration.textContent = formatTime(state.duration);
  }

  async function poll() {
    if (state.requestInFlight) return;
    state.requestInFlight = true;

    try {
      const response = await fetch(`${API_URL}?t=${Date.now()}`, {
        cache: 'no-store',
        credentials: 'same-origin'
      });
      if (!response.ok) throw new Error(`HTTP ${response.status}`);
      const payload = await response.json();
      apply(payload);
    } catch (error) {
      console.debug('[Flooxfluid] API unavailable', error);
    } finally {
      state.requestInFlight = false;
    }
  }

  if (hostSettings.showProgressBar !== false) setInterval(renderProgress, RENDER_MS);
  setInterval(poll, POLL_MS);
  poll();
})();
