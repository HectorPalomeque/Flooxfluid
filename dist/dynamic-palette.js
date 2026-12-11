(() => {
  'use strict';

  const state = {
    active: false,
    current: null,
    token: 0,
    targetKind: 'original',
    colorCount: 6,
    transitionSeconds: 5,
    appliedArtworkKey: null,
    processingArtworkKey: null,
    artworkGeneration: 0
  };

  const DEFAULT = Array.from({ length: 6 }, () => [64, 64, 64]);
  let diagnosticSaveCount = 0;

  const stateSummary = () => ({
    active: state.active,
    token: state.token,
    targetKind: state.targetKind,
    appliedArtworkKey: state.appliedArtworkKey,
    processingArtworkKey: state.processingArtworkKey,
    pendingArtworkKey: window.__flooxfluidDynamicAlbumArtPendingArtwork?.artworkKey || null,
    fluxSaveType: typeof window.__flooxfluidFluxSaveImage,
    fluxSetImageModeType: typeof window.__flooxfluidFluxSetImageMode,
    settingsReady: window.__flooxfluidFluxSettingsReady,
    colorMode: window.__flooxfluidFluxSettings?.colorMode || null
  });

  console.log('[FLOOX-DIAG][Dynamic] script loaded', stateSummary());

  const clamp = v => Math.max(0, Math.min(255, Math.round(v)));
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

  function luminance(r, g, b) {
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  }

  function saturation(r, g, b) {
    const maxV = Math.max(r, g, b) / 255;
    const minV = Math.min(r, g, b) / 255;
    if (maxV <= 0.000001) return 0;
    return (maxV - minV) / maxV;
  }

  function paletteBlob(colors) {
    const canvas = document.createElement('canvas');
    canvas.width = 256;
    canvas.height = 16;

    const ctx = canvas.getContext('2d');
    if (!ctx) throw new Error('2D canvas unavailable');

    const safe = Array.from(
      { length: Math.max(2, colors.length) },
      (_, i) => colors[i] || [64, 64, 64]
    );

    const grad = ctx.createLinearGradient(0, 0, 256, 0);
    const last = safe.length - 1;

    safe.forEach((c, i) => {
      grad.addColorStop(
        i / last,
        `rgb(${clamp(c[0])},${clamp(c[1])},${clamp(c[2])})`
      );
    });

    ctx.fillStyle = grad;
    ctx.fillRect(0, 0, 256, 16);

    return new Promise((resolve, reject) => {
      canvas.toBlob(
        blob => blob ? resolve(blob) : reject(new Error('PNG encoding failed')),
        'image/png'
      );
    });
  }

  async function waitForFluxBridge() {
    console.log('[FLOOX-DIAG][Dynamic] waitForFluxBridge begin', stateSummary());
    for (let i = 0; i < 300; i++) {
      if (
        typeof window.__flooxfluidFluxSetImageMode === 'function' &&
        typeof window.__flooxfluidFluxSaveImage === 'function'
      ) {
        console.log('[FLOOX-DIAG][Dynamic] waitForFluxBridge ready', { iteration: i, ...stateSummary() });
        return true;
      }
      await wait(20);
    }

    console.error('[FLOOX-DIAG][Dynamic] waitForFluxBridge timed out', stateSummary());
    return false;
  }

  async function activate() {
    console.log('[FLOOX-DIAG][Dynamic] activate entered', stateSummary());
    if (state.active) {
      console.log('[FLOOX-DIAG][Dynamic] activate already active', stateSummary());
      return 'already';
    }

    state.active = true;
    state.token++;
    state.targetKind = 'original';
    state.appliedArtworkKey = null;
    state.processingArtworkKey = null;

    console.log('[FLOOX-DIAG][Dynamic] activate state initialized', stateSummary());
    const bridgeReady = await waitForFluxBridge();
    if (!bridgeReady) {
      console.error('[Flooxfluid] Dynamic Album Art: Flux ImageFile bridge unavailable');
      state.active = false;
      return 'error';
    }

    try {
      console.log('[FLOOX-DIAG][Dynamic] loading Original palette colors');
      state.current = await imageColors('colors/original.png', state.colorCount);
      console.log('[FLOOX-DIAG][Dynamic] Original palette sampled', state.current);

      // This explicitly selects Flux's ImageFile color mode on every startup.
      // It does not depend on whether the Gumdrop button happened to be
      // selected/persisted from a previous browser session.
      console.log('[FLOOX-DIAG][Dynamic] calling __flooxfluidFluxSetImageMode(Original)', stateSummary());
      const activated =
        await window.__flooxfluidFluxSetImageMode('colors/original.png');
      console.log('[FLOOX-DIAG][Dynamic] __flooxfluidFluxSetImageMode resolved', { activated, ...stateSummary() });

      if (!activated) {
        throw new Error('Flux ImageFile mode activation failed');
      }

      console.log(
        '[Flooxfluid] Dynamic Album Art enabled; startup=Original'
      );

      // The first media poll can finish before Flux/WebGL is ready. Consume
      // the newest queued artwork now, so startup behaves exactly like a
      // later track change.
      const pending = window.__flooxfluidDynamicAlbumArtPendingArtwork;
      console.log('[FLOOX-DIAG][Dynamic] post-activation pending check', { hasPending: Boolean(pending), pendingKey: pending?.artworkKey || null, ...stateSummary() });
      if (pending) {
        console.log(
          '[Flooxfluid] Dynamic Album Art: applying queued startup artwork',
          pending.artworkKey
        );
        const result = await applyArtwork(
          pending.dataUrl,
          pending.artworkKey
        );
        console.log('[FLOOX-DIAG][Dynamic] queued startup apply result', { key: pending.artworkKey, result, ...stateSummary() });
        if (result === 'started' || result === 'already') {
          window.__flooxfluidDynamicAlbumArtPendingArtwork = null;
        }
      }

      console.log('[FLOOX-DIAG][Dynamic] activate complete', stateSummary());
      return 'ok';
    } catch (error) {
      console.error(
        '[Flooxfluid] Dynamic Album Art startup failed',
        error
      );
      state.active = false;
      return 'error';
    }
  }

  async function savePaletteWithFlux(colors) {
    if (typeof window.__flooxfluidFluxSaveImage !== 'function') {
      throw new Error('Flux save_image bridge unavailable');
    }

    diagnosticSaveCount++;
    if (diagnosticSaveCount <= 3 || diagnosticSaveCount % 30 === 0) {
      console.log('[FLOOX-DIAG][Dynamic] savePaletteWithFlux', {
        saveCount: diagnosticSaveCount,
        first: colors[0],
        last: colors[colors.length - 1],
        ...stateSummary()
      });
    }

    const blob = await paletteBlob(colors);
    const bitmap = await createImageBitmap(blob);

    try {
      window.__flooxfluidFluxSaveImage(bitmap);
      // The WASM renderer may consume the ImageBitmap asynchronously. Keep it
      // alive for one event-loop turn before closing it.
      await wait(0);
    } finally {
      bitmap.close();
    }
  }

  async function applyColors(colors, durationMs) {
    if (!state.active || !Array.isArray(colors) || colors.length < 2) {
      return 'ignored';
    }

    const token = ++state.token;
    const target = resamplePalette(colors.map(c => c.map(clamp)));
    console.log('[FLOOX-DIAG][Dynamic] applyColors begin', {
      token,
      durationMs,
      target,
      current: state.current,
      ...stateSummary()
    });
    const from = resamplePalette(state.current || DEFAULT);

    const duration = Math.max(
      1,
      Number(durationMs) || state.transitionSeconds * 1000
    );

    const frameInterval = 1000 / 30;
    const start = performance.now();
    let diagnosticMilestone = -1;

    try {
      while (true) {
        if (!state.active || token !== state.token) {
          console.warn('[FLOOX-DIAG][Dynamic] applyColors cancelled', { token, currentToken: state.token, active: state.active, ...stateSummary() });
          return 'cancelled';
        }

        const p = Math.min(1, (performance.now() - start) / duration);
        const e = p * p * (3 - 2 * p);
        const milestone = Math.min(4, Math.floor(p * 4));
        if (milestone !== diagnosticMilestone) {
          diagnosticMilestone = milestone;
          console.log('[FLOOX-DIAG][Dynamic] applyColors progress', { token, percent: Math.round(p * 100), ...stateSummary() });
        }

        const frame = from.map((c, j) =>
          c.map((v, k) =>
            Math.round(v + (target[j][k] - v) * e)
          )
        );

        await savePaletteWithFlux(frame);
        state.current = frame.map(c => c.slice());

        if (p >= 1) break;

        await wait(frameInterval);
      }

      state.current = target.map(c => c.slice());
      state.targetKind = 'artwork';
      console.log('[FLOOX-DIAG][Dynamic] applyColors completed', { token, ...stateSummary() });
      return 'started';
    } catch (error) {
      console.error(
        '[Flooxfluid] Dynamic Album Art transition failed',
        error
      );
      return 'error';
    }
  }

  async function applyOriginal(durationMs) {
    if (!state.active) return 'ignored';
    if (state.targetKind === 'original') return 'already';

    const generation = state.artworkGeneration;
    const target = await imageColors(
      'colors/original.png',
      state.colorCount
    );

    if (generation !== state.artworkGeneration || !state.active) return 'superseded';
    const result = await applyColors(
      target,
      durationMs || state.transitionSeconds * 1000
    );

    if (result === 'started' && generation === state.artworkGeneration) {
      await window.__flooxfluidFluxSetOriginalImageMode?.();
      state.current = target.map(c => c.slice());
      state.targetKind = 'original';
    }

    return result;
  }

  function resamplePalette(colors, count = state.colorCount) {
    if (!Array.isArray(colors) || colors.length === 0) {
      return Array.from(
        { length: count },
        () => [64, 64, 64]
      );
    }

    if (colors.length === count) {
      return colors.map(c => c.slice());
    }

    if (colors.length === 1) {
      return Array.from(
        { length: count },
        () => colors[0].slice()
      );
    }

    return Array.from({ length: count }, (_, i) => {
      const t = i / (count - 1);
      const pos = t * (colors.length - 1);
      const a = Math.floor(pos);
      const b = Math.min(colors.length - 1, a + 1);
      const f = pos - a;

      return [0, 1, 2].map(k =>
        Math.round(
          colors[a][k] +
          (colors[b][k] - colors[a][k]) * f
        )
      );
    });
  }

  async function imageColors(url, count = state.colorCount) {
    const response = await fetch(url, { cache: 'no-store' });
    if (!response.ok) {
      throw new Error(`Palette PNG HTTP ${response.status}`);
    }

    const bitmap = await createImageBitmap(await response.blob());

    const canvas = document.createElement('canvas');
    canvas.width = 256;
    canvas.height = 16;

    const ctx = canvas.getContext('2d', {
      willReadFrequently: true
    });

    if (!ctx) {
      bitmap.close();
      throw new Error('2D canvas unavailable');
    }

    ctx.drawImage(bitmap, 0, 0, 256, 16);
    bitmap.close();

    const pixels = ctx.getImageData(0, 0, 256, 16).data;
    const colors = [];
    const n = Math.max(2, count);

    for (let i = 0; i < n; i++) {
      const x = Math.min(
        255,
        Math.floor(((i + 0.5) / n) * 256)
      );

      let r = 0;
      let g = 0;
      let b = 0;
      let countPixels = 0;

      for (let y = 4; y < 12; y++) {
        for (
          let xx = Math.max(0, x - 2);
          xx <= Math.min(255, x + 2);
          xx++
        ) {
          const p = (y * 256 + xx) * 4;
          r += pixels[p];
          g += pixels[p + 1];
          b += pixels[p + 2];
          countPixels++;
        }
      }

      colors.push([
        Math.round(r / countPixels),
        Math.round(g / countPixels),
        Math.round(b / countPixels)
      ]);
    }

    return colors;
  }

  async function extractArtworkPalette(
    dataUrl,
    count = state.colorCount
  ) {
    const response = await fetch(dataUrl);
    if (!response.ok) {
      throw new Error('Could not decode artwork data URL');
    }

    const bitmap = await createImageBitmap(
      await response.blob()
    );

    const width = 64;
    const height = 64;

    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;

    const ctx = canvas.getContext('2d', {
      willReadFrequently: true
    });

    if (!ctx) {
      bitmap.close();
      throw new Error('2D canvas unavailable');
    }

    ctx.clearRect(0, 0, width, height);
    ctx.drawImage(bitmap, 0, 0, width, height);
    bitmap.close();

    const pixels = ctx.getImageData(
      0, 0, width, height
    ).data;

    const samples = [];

    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const p = (y * width + x) * 4;

        const r0 = pixels[p];
        const g0 = pixels[p + 1];
        const b0 = pixels[p + 2];
        const a = pixels[p + 3] / 255;

        if (a <= 0.05) continue;

        const luma = luminance(r0, g0, b0);
        const chroma =
          Math.max(r0, g0, b0) -
          Math.min(r0, g0, b0);

        const weight =
          0.35 +
          a * 0.65 +
          Math.min(1, chroma / 96) * 0.35 +
          (luma > 10 && luma < 245 ? 0.25 : 0);

        samples.push({
          r: r0 * a + 255 * (1 - a),
          g: g0 * a + 255 * (1 - a),
          b: b0 * a + 255 * (1 - a),
          weight
        });
      }
    }

    if (!samples.length) return null;

    const requestedCount = Math.max(
      6,
      Math.min(10, Math.round(count))
    );

    const candidateCount = Math.min(
      samples.length,
      Math.max(requestedCount * 3, requestedCount + 6)
    );

    const distance2 = (a, b) => {
      const dr = a[0] - b[0];
      const dg = a[1] - b[1];
      const db = a[2] - b[2];
      return dr * dr + dg * dg + db * db;
    };

    const sorted = samples.slice().sort(
      (a, b) =>
        luminance(a.r, a.g, a.b) -
        luminance(b.r, b.g, b.b)
    );

    const centers = [];

    for (let i = 0; i < candidateCount; i++) {
      const index = Math.floor(
        i * (sorted.length - 1) /
        Math.max(1, candidateCount - 1)
      );

      const s = sorted[index];

      centers.push([s.r, s.g, s.b]);
    }

    for (let iteration = 0; iteration < 10; iteration++) {
      const sums = Array.from(
        { length: candidateCount },
        () => [0, 0, 0]
      );
      const weights = Array(candidateCount).fill(0);

      for (const sample of samples) {
        const point = [sample.r, sample.g, sample.b];

        let best = 0;
        let bestDistance = Infinity;

        for (let i = 0; i < candidateCount; i++) {
          const d = distance2(point, centers[i]);

          if (d < bestDistance) {
            bestDistance = d;
            best = i;
          }
        }

        sums[best][0] += sample.r * sample.weight;
        sums[best][1] += sample.g * sample.weight;
        sums[best][2] += sample.b * sample.weight;
        weights[best] += sample.weight;
      }

      for (let i = 0; i < candidateCount; i++) {
        if (weights[i] <= 0) continue;

        centers[i][0] = sums[i][0] / weights[i];
        centers[i][1] = sums[i][1] / weights[i];
        centers[i][2] = sums[i][2] / weights[i];
      }
    }

    const clusterWeights = Array(candidateCount).fill(0);
    let totalWeight = 0;

    for (const sample of samples) {
      const point = [sample.r, sample.g, sample.b];

      let best = 0;
      let bestDistance = Infinity;

      for (let i = 0; i < candidateCount; i++) {
        const d = distance2(point, centers[i]);

        if (d < bestDistance) {
          bestDistance = d;
          best = i;
        }
      }

      clusterWeights[best] += sample.weight;
      totalWeight += sample.weight;
    }

    if (totalWeight <= 0) return null;

    const candidates = [];

    for (let i = 0; i < candidateCount; i++) {
      if (clusterWeights[i] <= 0) continue;

      const color = centers[i];
      const luma = luminance(
        color[0], color[1], color[2]
      );

      const sat = saturation(
        color[0], color[1], color[2]
      );

      const chroma =
        Math.max(color[0], color[1], color[2]) -
        Math.min(color[0], color[1], color[2]);

      const coverage =
        clusterWeights[i] / totalWeight;

      const nearBlack =
        luma <= 18 && chroma <= 34;

      const nearWhite =
        luma >= 245 && chroma <= 34;

      const dominantUnsafe =
        coverage >= 0.85 &&
        (
          (luma <= 48 && chroma <= 50) ||
          (luma >= 225 && chroma <= 50)
        );

      if (nearBlack || nearWhite || dominantUnsafe) {
        continue;
      }

      candidates.push({
        color,
        coverage,
        luminance: luma,
        saturation: sat
      });
    }

    candidates.sort((a, b) => {
      const aSafe =
        Math.min(a.luminance, 255 - a.luminance) / 127.5;

      const bSafe =
        Math.min(b.luminance, 255 - b.luminance) / 127.5;

      const aScore =
        a.coverage * 0.55 +
        a.saturation * 0.25 +
        aSafe * 0.20;

      const bScore =
        b.coverage * 0.55 +
        b.saturation * 0.25 +
        bSafe * 0.20;

      if (Math.abs(aScore - bScore) > 0.0001) {
        return bScore - aScore;
      }

      return a.luminance - b.luminance;
    });

    let selected = candidates
      .slice(0, requestedCount);

    if (selected.length < requestedCount) {
      const seedColors = selected.map(
        candidate => candidate.color.slice()
      );

      if (!seedColors.length) {
        selected = Array.from(
          { length: requestedCount },
          (_, i) => {
            const v =
              64 +
              40 *
              i /
              Math.max(1, requestedCount - 1);

            return {
              color: [v, v, v],
              coverage: 0,
              luminance: v,
              saturation: 0
            };
          }
        );
      } else {
        const factors =
          [1, 1.20, 0.82, 1.35, 0.70, 1.50];

        let variantIndex = 0;

        while (selected.length < requestedCount) {
          const base =
            seedColors[
              variantIndex % seedColors.length
            ];

          const cycle =
            Math.floor(
              variantIndex / seedColors.length
            );

          const factor =
            factors[
              Math.min(
                cycle,
                factors.length - 1
              )
            ];

          let variant =
            base.map(v => v * factor);

          let luma = luminance(
            variant[0],
            variant[1],
            variant[2]
          );

          const minimumLuma =
            64 + selected.length * 2;

          if (luma < minimumLuma) {
            const lift =
              minimumLuma - luma;

            variant =
              variant.map(v => v + lift);
          }

          luma = luminance(
            variant[0],
            variant[1],
            variant[2]
          );

          if (luma > 235) {
            const excess =
              luma - 235;

            variant =
              variant.map(v => v - excess);
          }

          variant =
            variant.map(
              v => Math.max(
                0,
                Math.min(255, v)
              )
            );

          selected.push({
            color: variant,
            coverage: 0,
            luminance: luminance(
              variant[0],
              variant[1],
              variant[2]
            ),
            saturation: saturation(
              variant[0],
              variant[1],
              variant[2]
            )
          });

          variantIndex++;
        }
      }
    }

    let averageLuma =
      selected.reduce(
        (sum, c) => sum + c.luminance,
        0
      ) /
      Math.max(1, selected.length);

    const darkRatio =
      selected.filter(
        c => c.luminance < 36
      ).length /
      Math.max(1, selected.length);

    const lightRatio =
      selected.filter(
        c => c.luminance > 225
      ).length /
      Math.max(1, selected.length);

    if (averageLuma < 42 || darkRatio >= 0.70) {
      selected =
        selected.map(c => {
          if (c.luminance >= 64) {
            return c;
          }

          const lift =
            64 - c.luminance;

          const color =
            c.color.map(
              v => Math.max(
                0,
                Math.min(255, v + lift)
              )
            );

          return {
            color,
            coverage: c.coverage,
            luminance: luminance(
              color[0],
              color[1],
              color[2]
            ),
            saturation: saturation(
              color[0],
              color[1],
              color[2]
            )
          };
        });
    } else if (
      averageLuma > 210 ||
      lightRatio >= 0.70
    ) {
      selected =
        selected.map(c => {
          if (c.luminance <= 198) {
            return c;
          }

          const lower =
            c.luminance - 198;

          const color =
            c.color.map(
              v => Math.max(
                0,
                Math.min(255, v - lower)
              )
            );

          return {
            color,
            coverage: c.coverage,
            luminance: luminance(
              color[0],
              color[1],
              color[2]
            ),
            saturation: saturation(
              color[0],
              color[1],
              color[2]
            )
          };
        });
    }

    averageLuma =
      selected.reduce(
        (sum, c) => sum + c.luminance,
        0
      ) /
      Math.max(1, selected.length);

    if (averageLuma < 64) {
      const lift = 64 - averageLuma;

      selected =
        selected.map(c => {
          const color =
            c.color.map(
              v => Math.max(
                0,
                Math.min(255, v + lift)
              )
            );

          return {
            color,
            coverage: c.coverage,
            luminance: luminance(
              color[0],
              color[1],
              color[2]
            ),
            saturation: saturation(
              color[0],
              color[1],
              color[2]
            )
          };
        });
    }

    selected.sort(
      (a, b) => a.luminance - b.luminance
    );

    return selected
      .slice(0, requestedCount)
      .map(c => [
        clamp(c.color[0]),
        clamp(c.color[1]),
        clamp(c.color[2])
      ]);
  }

  async function applyArtwork(
    dataUrl,
    artworkKey
  ) {
    console.log('[FLOOX-DIAG][Dynamic] applyArtwork entered', {
      artworkKey,
      dataUrlLength: dataUrl ? dataUrl.length : 0,
      ...stateSummary()
    });
    if (!dataUrl || !artworkKey) {
      return 'ignored';
    }

    // If Flux has not exposed save_image yet, preserve the artwork and let
    // activate() retry it after the renderer is ready. Do not discard the
    // first track.
    if (
      !state.active ||
      typeof window.__flooxfluidFluxSaveImage !== 'function'
    ) {
      window.__flooxfluidDynamicAlbumArtPendingArtwork = {
        dataUrl,
        artworkKey
      };
      console.log(
        '[Flooxfluid] Dynamic Album Art: queued artwork until Flux is ready',
        artworkKey
      );
      return 'queued';
    }

    if (state.appliedArtworkKey === artworkKey) {
      console.log('[FLOOX-DIAG][Dynamic] applyArtwork skipped: already applied', { artworkKey, ...stateSummary() });
      return 'already';
    }

    const generation = ++state.artworkGeneration;
    state.processingArtworkKey = artworkKey;

    try {
      console.log('[FLOOX-DIAG][Dynamic] extracting artwork palette', { artworkKey });
      const colors =
        await extractArtworkPalette(
          dataUrl,
          state.colorCount
        );
      console.log('[FLOOX-DIAG][Dynamic] artwork palette extraction complete', { artworkKey, colors });

      if (generation !== state.artworkGeneration || !state.active) return 'superseded';
      state.targetKind = 'artwork';
      let transitionResult;

      if (!colors || colors.length < 2) {
        const fallback = Array.from(
          { length: state.colorCount },
          (_, i) => {
            const v =
              64 +
              40 *
              i /
              Math.max(1, state.colorCount - 1);

            return [
              Math.round(v),
              Math.round(v),
              Math.round(v)
            ];
          }
        );

        transitionResult = await applyColors(
          fallback,
          state.transitionSeconds * 1000
        );
        console.log('[FLOOX-DIAG][Dynamic] fallback transition result', { artworkKey, transitionResult, ...stateSummary() });
      } else {
        console.log(
          '[Flooxfluid] Dynamic Album Art palette:',
          colors.map(
            c =>
              '#' +
              c
                .map(
                  v =>
                    v
                      .toString(16)
                      .padStart(2, '0')
                )
                .join('')
          )
        );

        transitionResult = await applyColors(
          colors,
          state.transitionSeconds * 1000
        );
        console.log('[FLOOX-DIAG][Dynamic] artwork transition result', { artworkKey, transitionResult, ...stateSummary() });
      }

      if (generation !== state.artworkGeneration) return 'superseded';
      if (transitionResult !== 'started') {
        console.warn('[FLOOX-DIAG][Dynamic] applyArtwork not committed because transition did not complete', { artworkKey, transitionResult, ...stateSummary() });
        return transitionResult;
      }

      state.appliedArtworkKey = artworkKey;
      state.targetKind = 'artwork';
      console.log('[FLOOX-DIAG][Dynamic] applyArtwork committed key', { artworkKey, ...stateSummary() });

      return 'started';
    } catch (error) {
      console.error(
        '[Flooxfluid] Dynamic Album Art artwork processing failed',
        error
      );
      return 'error';
    } finally {
      if (
        generation === state.artworkGeneration && state.processingArtworkKey === artworkKey
      ) {
        state.processingArtworkKey = null;
      }
    }
  }

  window.__flooxfluidSetDynamicAlbumArtSettings =
    function(count, duration) {
      if (Number.isFinite(count)) {
        state.colorCount =
          Math.max(
            6,
            Math.min(
              10,
              Math.round(count)
            )
          );
      }

      if (Number.isFinite(duration)) {
        state.transitionSeconds =
          Math.max(
            2,
            Math.min(
              10,
              Number(duration)
            )
          );
      }

      return 'ok';
    };

  window.__flooxfluidSetDynamicAlbumArtMediaPresence =
    function(present) {
      console.log('[FLOOX-DIAG][Dynamic] media presence update', { present, ...stateSummary() });
      if (present) return;
      state.artworkGeneration++;
      window.__flooxfluidDynamicAlbumArtPendingArtwork = null;
      if (!state.active) return;

      state.appliedArtworkKey = null;
      state.processingArtworkKey = null;

      void applyOriginal(
        state.transitionSeconds * 1000
      );
    };

  window.__flooxfluidEnableDynamicAlbumArt =
    activate;

  window.__flooxfluidApplyDynamicAlbumArtArtwork =
    applyArtwork;

  window.__flooxfluidDynamicAlbumArtDebugState = () => ({ ...stateSummary(), saveCount: diagnosticSaveCount });

  window.__flooxfluidDynamicAlbumArtReady =
    (async () => {
      window.__flooxfluidSetDynamicAlbumArtSettings(
        window.__flooxfluidWindowsSettings?.artworkColorCount ?? 6,
        window.__flooxfluidWindowsSettings?.transitionSeconds ?? 5
      );
      if (window.__flooxfluidWindowsSettings && window.__flooxfluidWindowsSettings.colorMode !== 'Dynamic Album Art') return 'disabled';
      const result = await activate();
      console.log('[FLOOX-DIAG][Dynamic] auto-activation promise resolved', { result, ...stateSummary() });
      return result;
    })();
})();
