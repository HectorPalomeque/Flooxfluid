(() => {
  'use strict';

  console.log('[FLOOX-DIAG][Probe] diagnostic probe loaded');
  let last = '';
  let ticks = 0;

  function simplifyColorMode(mode) {
    try { return JSON.parse(JSON.stringify(mode)); }
    catch (_) { return String(mode); }
  }

  function snapshot() {
    let dynamicState = null;
    try {
      dynamicState = typeof window.__flooxfluidDynamicAlbumArtDebugState === 'function'
        ? window.__flooxfluidDynamicAlbumArtDebugState()
        : null;
    } catch (error) {
      dynamicState = { debugStateError: String(error) };
    }

    return {
      fluxPresent: Boolean(window.__flooxfluidFlux),
      nativeAnimateType: typeof window.__flooxfluidFluxNativeAnimate,
      saveImageType: typeof window.__flooxfluidFluxSaveImage,
      setImageModeType: typeof window.__flooxfluidFluxSetImageMode,
      setOriginalModeType: typeof window.__flooxfluidFluxSetOriginalImageMode,
      settingsReady: window.__flooxfluidFluxSettingsReady,
      settingsPresent: Boolean(window.__flooxfluidFluxSettings),
      colorMode: simplifyColorMode(window.__flooxfluidFluxSettings?.colorMode),
      dynamicApplyType: typeof window.__flooxfluidApplyDynamicAlbumArtArtwork,
      dynamicEnableType: typeof window.__flooxfluidEnableDynamicAlbumArt,
      dynamicPendingKey: window.__flooxfluidDynamicAlbumArtPendingArtwork?.artworkKey || null,
      dynamicState
    };
  }

  function probe() {
    ticks++;
    const current = snapshot();
    let signature;
    try { signature = JSON.stringify(current); }
    catch (_) { signature = String(current); }

    if (signature !== last) {
      last = signature;
      console.log('[FLOOX-DIAG][Probe] bridge state changed', current);
    } else if (ticks % 40 === 0) {
      console.log('[FLOOX-DIAG][Probe] heartbeat', current);
    }
  }

  setInterval(probe, 250);
  probe();
})();
