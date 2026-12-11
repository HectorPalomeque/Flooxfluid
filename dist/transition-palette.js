(() => {
  const state = {
    active: false,
    token: 0,
    timer: null,
    currentIndex: -1,
    currentCycle: null,
    currentColors: null,
    transitioning: false,
    gumdropOverridePath: null,
    displayMode: 'simultaneous',
    displaySlot: 0,
    sessionStartMs: 0,
    config: {
      changeMinutes: 3,
      randomOrder: true,
      activePaletteIds: ['original','plasma','poolside','gumdrop','silver','freedom'],
      customOrder: ['original','plasma','poolside','gumdrop','silver','freedom'],
      transitionSeconds: 5,
      colorCount: 6
    },
    originalFetch: window.fetch.bind(window)
  };

  const BASE = 'colors/';
  const ALL_PALETTE_IDS = ['original','plasma','poolside','gumdrop','silver','freedom'];
  const PALETTES = [
    { id: 'original', file: 'original.png' },
    { id: 'plasma', file: 'plasma.png' },
    { id: 'poolside', file: 'poolside.png' },
    { id: 'gumdrop', file: 'gumdrop.png' },
    { id: 'silver', file: 'silver.png' },
    { id: 'freedom', file: 'freedom.png' }
  ];

  const clamp = v => Math.max(0, Math.min(255, Math.round(v)));
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const keyColors = new Map();

  function log(msg) { console.log('[Flooxfluid] ' + msg); }
  function err(msg) { console.error('[Flooxfluid] ' + msg); }
  function isGumdropURL(input) {
    const raw = typeof input === 'string' ? input : (input && input.url) || '';
    return /(^|\/)colors\/gumdrop\.png(?:[?#].*)?$/i.test(raw);
  }

  async function imageBlobFor(path) {
    const response = await state.originalFetch(path, { cache: 'no-store' });
    if (!response.ok) throw new Error(`Palette PNG HTTP ${response.status}: ${path}`);
    return await response.blob();
  }

  // Exactly the same proven mechanism used by the working Dynamic Album Art branch:
  // when Flux asks for Gumdrop, supply the currently selected transition PNG instead.
  window.fetch = async function(input, init) {
    if (state.active && isGumdropURL(input) && state.gumdropOverridePath) {
      const blob = await imageBlobFor(BASE + state.gumdropOverridePath);
      log('Transitions Palette intercepted Gumdrop request -> ' + state.gumdropOverridePath);
      return new Response(blob, {
        status: 200,
        headers: { 'Content-Type': 'image/png', 'Cache-Control': 'no-store' }
      });
    }
    return state.originalFetch(input, init);
  };

  async function waitForFluxBridge() {
    for (let i = 0; i < 240; i++) {
      if (typeof window.__flooxfluidFluxSaveImage === 'function') return true;
      await wait(25);
    }
    return false;
  }

  async function activateImageMode(initialIndex) {
    return await window.__flooxfluidFluxSetImageMode(BASE + PALETTES[initialIndex].file);
  }

  async function imageBitmapFor(path) {
    const blob = await imageBlobFor(path);
    return createImageBitmap(blob);
  }

  async function saveImageBitmap(bitmap) {
    if (typeof window.__flooxfluidFluxSaveImage !== 'function') {
      throw new Error('Flux save_image bridge unavailable');
    }
    window.__flooxfluidFluxSaveImage(bitmap);
  }

  async function saveConfiguredPalette(index) {
    if (state.config.colorCount !== 6) {
      await saveInterpolatedPalette(await extractPaletteColors(index));
      return;
    }
    const bitmap = await imageBitmapFor(BASE + PALETTES[index].file);
    try { await saveImageBitmap(bitmap); }
    finally { bitmap.close(); }
  }

  async function extractPaletteColors(index) {
    const colorCount = state.config.colorCount;
    const key = index + ':' + colorCount;
    if (keyColors.has(key)) return keyColors.get(key).map(c => c.slice());

    const bitmap = await imageBitmapFor(BASE + PALETTES[index].file);
    try {
      const w = Math.min(192, bitmap.width || 192);
      const h = Math.min(64, bitmap.height || 64);
      const canvas = document.createElement('canvas');
      canvas.width = w;
      canvas.height = h;
      const ctx = canvas.getContext('2d', { willReadFrequently: true });
      if (!ctx) throw new Error('2D canvas unavailable');
      ctx.drawImage(bitmap, 0, 0, w, h);
      const data = ctx.getImageData(0, 0, w, h).data;
      const samples = [];
      const yStep = Math.max(1, Math.floor(h / 32));
      const xStep = Math.max(1, Math.floor(w / 96));
      for (let y = 0; y < h; y += yStep) {
        for (let x = 0; x < w; x += xStep) {
          const p = (y * w + x) * 4;
          if (data[p + 3] < 13) continue;
          samples.push([data[p], data[p + 1], data[p + 2]]);
        }
      }
      if (!samples.length) throw new Error('No pixels in palette PNG');

      const centers = Array.from({ length: colorCount }, (_, i) =>
        samples[Math.round(i * (samples.length - 1) / (colorCount - 1))].slice()
      );
      const dist2 = (a, b) => {
        const dr = a[0] - b[0], dg = a[1] - b[1], db = a[2] - b[2];
        return dr * dr + dg * dg + db * db;
      };

      for (let round = 0; round < 8; round++) {
        const sums = Array.from({ length: colorCount }, () => [0, 0, 0]);
        const counts = Array(colorCount).fill(0);
        for (const sample of samples) {
          let best = 0, bestDist = Infinity;
          for (let i = 0; i < colorCount; i++) {
            const d = dist2(sample, centers[i]);
            if (d < bestDist) { bestDist = d; best = i; }
          }
          sums[best][0] += sample[0];
          sums[best][1] += sample[1];
          sums[best][2] += sample[2];
          counts[best]++;
        }
        for (let i = 0; i < colorCount; i++) {
          if (counts[i]) centers[i] = sums[i].map(v => v / counts[i]);
        }
      }

      centers.sort((a, b) => {
        const la = .2126 * a[0] + .7152 * a[1] + .0722 * a[2];
        const lb = .2126 * b[0] + .7152 * b[1] + .0722 * b[2];
        return la - lb;
      });

      const result = centers.map(c => c.map(clamp));
      keyColors.set(key, result);
      return result.map(c => c.slice());
    } finally {
      bitmap.close();
    }
  }

  async function saveInterpolatedPalette(colors) {
    const canvas = document.createElement('canvas');
    canvas.width = 256;
    canvas.height = 16;
    const ctx = canvas.getContext('2d');
    if (!ctx) throw new Error('2D canvas unavailable');
    const colorCount = colors.length;
    if (colorCount < 2) throw new Error('Palette requires at least two colors');
    const grad = ctx.createLinearGradient(0, 0, 256, 0);
    for (let i = 0; i < colorCount; i++) {
      const c = colors[i] || [64, 64, 64];
      grad.addColorStop(i / (colorCount - 1), `rgb(${clamp(c[0])},${clamp(c[1])},${clamp(c[2])})`);
    }
    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, 256, 16);
    const blob = await new Promise((resolve, reject) =>
      canvas.toBlob(b => b ? resolve(b) : reject(new Error('PNG encoding failed')), 'image/png')
    );
    const bitmap = await createImageBitmap(blob);
    try { await saveImageBitmap(bitmap); }
    finally { bitmap.close(); }
  }

  function normalizeConfig(input) {
    const c = input || {};
    const active = ALL_PALETTE_IDS.filter(id => Array.isArray(c.activePaletteIds) && c.activePaletteIds.includes(id));
    const safeActive = active.length >= 2 ? active : ['original', 'gumdrop'];
    const custom = [];
    if (Array.isArray(c.customOrder)) {
      for (const id of c.customOrder) if (safeActive.includes(id) && !custom.includes(id)) custom.push(id);
    }
    for (const id of safeActive) if (!custom.includes(id)) custom.push(id);
    return {
      changeMinutes: Math.max(0.5, Math.min(60, Number(c.changeMinutes) || 3)),
      randomOrder: c.randomOrder !== false,
      activePaletteIds: safeActive,
      customOrder: custom,
      transitionSeconds: Math.max(2, Math.min(10, Number(c.transitionSeconds) || 5)),
      colorCount: Math.max(6, Math.min(10, Math.round(Number(c.colorCount)) || 6))
    };
  }

  function activeIndices() {
    return PALETTES.map((p, i) => state.config.activePaletteIds.includes(p.id) ? i : -1).filter(i => i >= 0);
  }

  function cycleMs() { return state.config.changeMinutes * 60000; }
  function transitionMs() { return state.config.transitionSeconds * 1000; }

  // Deterministic pseudo-random order derived only from the wall-clock cycle.
  // Both displays therefore compute the same palette sequence independently,
  // without needing to share a WebView/localStorage origin.
  function seededPermutation(seed) {
    const order = activeIndices();
    let x = (Math.imul(seed ^ 0x9e3779b9, 2654435761) >>> 0) || 1;
    const rand = () => {
      x ^= x << 13; x >>>= 0;
      x ^= x >>> 17; x >>>= 0;
      x ^= x << 5; x >>>= 0;
      return x / 4294967296;
    };
    for (let i = order.length - 1; i > 0; i--) {
      const k = Math.floor(rand() * (i + 1));
      [order[i], order[k]] = [order[k], order[i]];
    }
    return order;
  }

  function cycleOrder(cycle) {
    const active = activeIndices();
    if (state.config.randomOrder) return seededPermutation(cycle);
    const order = state.config.customOrder
      .map(id => PALETTES.findIndex(p => p.id === id))
      .filter(i => i >= 0 && active.includes(i));
    for (const i of active) if (!order.includes(i)) order.push(i);
    return order;
  }

  // RANDOMIZED MODE (v74-derived): wall-clock synchronized cycles.
  // Every WebView computes the same shuffled order for a given wall-clock cycle.
  // In Alternate mode, each display gets a deterministic slot. Immediate-repeat
  // protection is evaluated independently for each display: displays may show
  // the same palette as one another, but an individual display may never receive
  // the same palette in two consecutive randomized cycles.
  function randomizedCycleOrder(cycle) {
    return cycleOrder(cycle);
  }

  // RANDOMIZED MODE: every display/WebView owns its own immediate-repeat guard.
  // All displays still use the same wall-clock cycle boundaries and the same
  // seeded order for a given cycle. The authoritative value for no-repeat is
  // the palette actually applied to this display (state.currentIndex), not a
  // predicted previous-cycle slot. Displays may show the same palette as one
  // another; only an immediate repeat on the same display is forbidden.
  function randomizedPaletteForDisplay(cycle, slot) {
    const order = randomizedCycleOrder(cycle);
    if (!order.length) return 0;
    if (order.length === 1) return order[0];

    const safeSlot = Number.isFinite(Number(slot))
      ? Math.max(0, Math.floor(Number(slot)))
      : 0;
    const current = state.currentIndex;
    const position = safeSlot % order.length;
    let candidate = order[position];

    if (candidate === current) {
      for (let offset = 1; offset < order.length; offset++) {
        const alternative = order[(position + offset) % order.length];
        if (alternative !== current) {
          candidate = alternative;
          break;
        }
      }
    }

    return candidate;
  }

  function paletteForCycle(cycle) {
    if (!state.config.randomOrder) {
      const order = cycleOrder(cycle);
      if (!order.length) return 0;
      if (state.displayMode === 'alternate') {
        return order[state.displaySlot % order.length];
      }
      return order[cycle % order.length];
    }

    return randomizedPaletteForDisplay(
      cycle,
      state.displayMode === 'alternate' ? state.displaySlot : 0
    );
  }

  // IMPORTANT: Transition timing is session-relative, not wall-clock-relative.
  // The counter starts when the screensaver rendering session starts and resets
  // when the Flux WebView/Transition branch is enabled again. This prevents
  // elapsed real-world time while the screensaver is not rendering from
  // advancing the palette sequence in the background.
  function sessionElapsedMs(now = performance.now()) {
    return state.sessionStartMs > 0 ? Math.max(0, now - state.sessionStartMs) : 0;
  }

  // TWO EXPLICIT TIMING MODES:
  // 1) Randomized order ON  -> wall-clock cycles, preserving the proven v74
  //    deterministic multi-display synchronization.
  // 2) Randomized order OFF -> session-relative monotonic cycles, starting at
  //    position 1 when this rendering session begins and never advancing while
  //    the screensaver is not rendering.
  function wallClockCycleNumber(now = Date.now()) {
    return Math.floor(now / cycleMs());
  }

  function wallClockMsToBoundary(now = Date.now(), cycle = wallClockCycleNumber(now)) {
    return (cycle + 1) * cycleMs() - now;
  }

  function sessionElapsedMs(now = performance.now()) {
    return state.sessionStartMs > 0 ? Math.max(0, now - state.sessionStartMs) : 0;
  }

  function sessionCycleNumber(now = performance.now()) {
    return Math.floor(sessionElapsedMs(now) / cycleMs());
  }

  function sessionMsToBoundary(now = performance.now(), cycle = sessionCycleNumber(now)) {
    return (cycle + 1) * cycleMs() - sessionElapsedMs(now);
  }

  function timingCycleNumber() {
    return state.config.randomOrder ? wallClockCycleNumber() : sessionCycleNumber();
  }

  function timingMsToBoundary(nowWall = Date.now(), nowMono = performance.now(), cycle = timingCycleNumber()) {
    if (state.config.randomOrder) return wallClockMsToBoundary(nowWall, cycle);
    return sessionMsToBoundary(nowMono, cycle);
  }

  async function transitionToIndex(nextIndex, token) {
    const from = (state.currentColors || []).map(c => c.slice());
    const target = await extractPaletteColors(nextIndex);
    if (!from.length) {
      await saveConfiguredPalette(nextIndex);
      state.currentIndex = nextIndex;
      state.currentColors = target.map(c => c.slice());
      return;
    }

    log('Transitions Palette: synchronized transition from ' +
        (state.currentIndex >= 0 ? PALETTES[state.currentIndex].file : 'none') +
        ' to ' + PALETTES[nextIndex].file +
        ' | mode=' + (state.config.randomOrder ? 'random-wall-clock' : 'custom-session') +
        ' | display=' + state.displaySlot);
    const transitionMs = state.config.transitionSeconds * 1000;
    const steps = Math.max(2, Math.round(state.config.transitionSeconds * 24));
    const intervalMs = transitionMs / steps;
    const start = performance.now();
    for (let i = 0; i <= steps; i++) {
      if (!state.active || token !== state.token) return;
      const p = Math.min(1, (performance.now() - start) / transitionMs);
      const e = p * p * (3 - 2 * p);
      const frame = from.map((c, j) =>
        c.map((v, k) => v + (target[j][k] - v) * e)
      );
      await saveInterpolatedPalette(frame);
      state.currentColors = frame.map(c => c.slice());
      if (p >= 1) break;
      await wait(intervalMs);
    }

    if (!state.active || token !== state.token) return;
    // Keep the original PNG at the baseline of six; other counts use a gradient.
    await saveConfiguredPalette(nextIndex);
    state.currentIndex = nextIndex;
    state.currentColors = target.map(c => c.slice());
    log('Transitions Palette: configured palette applied = ' + PALETTES[nextIndex].file);
  }

  function stopTimer() {
    if (state.timer) { clearTimeout(state.timer); state.timer = null; }
  }

  function scheduleForCurrentTiming() {
    stopTimer();
    if (!state.active) return;

    const wallNow = Date.now();
    const monoNow = performance.now();
    const cycle = timingCycleNumber();
    const nextBoundaryDelay = timingMsToBoundary(wallNow, monoNow, cycle);
    if (state.currentCycle > cycle) {
      state.timer = setTimeout(scheduleForCurrentTiming, Math.max(10, nextBoundaryDelay + 10)); return;
    }
    const current = paletteForCycle(cycle);
    const next = paletteForCycle(cycle + 1);

    // The configured interval is the complete cycle. The transition occupies
    // the final transitionSeconds of that cycle, so interval >= 30 s and
    // transition <= 10 s can never overlap.
    const transitionDelay = Math.max(0, nextBoundaryDelay - transitionMs());
    state.timer = setTimeout(() => runTimedTransition(cycle, next), transitionDelay);
  }

  async function runTimedTransition(cycle, nextIndex) {
    if (!state.active || state.transitioning) return;
    const token = ++state.token;
    state.transitioning = true;
    try {
      const actualCycle = timingCycleNumber();
      if (actualCycle !== cycle) {
        nextIndex = paletteForCycle(actualCycle + 1);
      }

      // Final authoritative no-repeat guard for randomized mode. This is per
      // WebView/display and therefore handles any number of displays correctly.
      if (state.config.randomOrder && nextIndex === state.currentIndex) {
        const order = randomizedCycleOrder(actualCycle + 1);
        const pos = Math.max(0, order.indexOf(nextIndex));
        for (let offset = 1; offset < order.length; offset++) {
          const alternative = order[(pos + offset) % order.length];
          if (alternative !== state.currentIndex) {
            nextIndex = alternative;
            break;
          }
        }
      }

      await transitionToIndex(nextIndex, token);
      if (state.active && token === state.token) state.currentCycle = actualCycle + 1;
    } catch (e) {
      err('Transitions Palette failed: ' + e.message);
    } finally {
      state.transitioning = false;
      if (state.active) scheduleForCurrentTiming();
    }
  }

  async function initializeForCurrentTiming() {
    if (!(await waitForFluxBridge())) throw new Error('Flux save_image bridge unavailable');

    // The session-relative clock is used ONLY for custom-order mode.
    // Randomized mode deliberately retains the wall-clock behavior from v74.
    if (!state.config.randomOrder) {
      state.sessionStartMs = performance.now();
    } else {
      state.sessionStartMs = 0;
    }

    const cycle = timingCycleNumber();
    const currentIndex = paletteForCycle(cycle);
    state.currentCycle = cycle;
    state.currentIndex = currentIndex;
    state.gumdropOverridePath = PALETTES[currentIndex].file;
    state.currentColors = await extractPaletteColors(currentIndex);

    const ok = await activateImageMode(currentIndex);
    if (!ok) throw new Error('Could not activate Flux Gumdrop/ImageFile path');

    await saveConfiguredPalette(currentIndex);
    log('Transitions Palette initial palette = ' + PALETTES[currentIndex].file + ' | timing=' + (state.config.randomOrder ? 'WALL-CLOCK' : 'SESSION') + ' | cycle=' + cycle + ' | interval=' + state.config.changeMinutes + ' min | transition=' + state.config.transitionSeconds + ' s');

    // In wall-clock mode, a newly created WebView may start near a cycle
    // boundary. Preserve v74 behavior and catch up immediately if already in
    // the transition window. In session mode, startup always begins at cycle 0.
    if (state.config.randomOrder) {
      const toBoundary = wallClockMsToBoundary(Date.now(), cycle);
      if (toBoundary <= state.config.transitionSeconds * 1000 + 150) {
        const nextIndex = paletteForCycle(cycle + 1);
        const token = ++state.token;
        state.transitioning = true;
        try { await transitionToIndex(nextIndex, token); }
        finally { state.transitioning = false; }
      }
    }

    scheduleForCurrentTiming();
  }

  window.__flooxfluidSetTransitionsPaletteDisplayMode = function(mode, slot) {
    state.displayMode = mode === 'alternate' ? 'alternate' : 'simultaneous';
    state.displaySlot = Math.max(0, Number.isFinite(Number(slot)) ? Number(slot) : 0);
    log('Transitions Palette display mode = ' + state.displayMode + ', display slot = ' + state.displaySlot);
    return 'ok';
  };

  window.__flooxfluidConfigureTransitionsPalette = function(config) {
    state.config = normalizeConfig(config);
    stopTimer();
    if (state.active) {
      state.token++;
      state.transitioning = false;
      const cycle = timingCycleNumber();
      const desired = paletteForCycle(cycle);

      // Configuration changes never alter the renderer architecture. They only
      // update the active scheduler. If the current palette is no longer valid,
      // move to the appropriate palette for the new mode immediately.
      const currentValid = state.currentIndex >= 0 && state.config.activePaletteIds.includes(PALETTES[state.currentIndex]?.id);
      const needsPaletteChange = !currentValid || state.currentIndex !== desired;
      if (needsPaletteChange) {
        state.currentIndex = desired;
        extractPaletteColors(desired).then(colors => {
          if (!state.active) return;
          return saveConfiguredPalette(desired).then(() => {
            state.currentColors = colors.map(c => c.slice());
            scheduleForCurrentTiming();
          });
        }).catch(e => {
          err('Transitions Palette reconfiguration apply failed: ' + e.message);
          scheduleForCurrentTiming();
        });
      } else {
        scheduleForCurrentTiming();
      }
    }
    log('Transitions Palette settings: ' + JSON.stringify(state.config));
    return 'ok';
  };

  window.__flooxfluidEnableTransitionsPalette = function() {
    state.config = normalizeConfig(state.config);
    state.sessionStartMs = state.config.randomOrder ? 0 : performance.now();
    state.currentCycle = 0;
    state.currentIndex = -1;
    state.currentColors = null;
    state.active = true;
    state.token++;
    state.transitioning = false;
    stopTimer();
    initializeForCurrentTiming().catch(e => {
      state.active = false;
      stopTimer();
      state.sessionStartMs = 0;
      err('Transitions Palette startup failed: ' + e.message);
    });
    return 'ok';
  };

})();
