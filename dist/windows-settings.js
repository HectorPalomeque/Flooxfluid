(() => {
  const cfg = window.__flooxfluidWindowsSettings;
  if (!cfg) return;
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  window.__flooxfluidWindowsReady = (async () => {
    for (let attempt = 0; attempt < 400; attempt++) {
      if (window.__flooxfluidFluxSettingsReady && typeof window.__flooxfluidFluxSetImageMode === 'function') break;
      await wait(25);
    }
    if (!window.__flooxfluidFluxSettingsReady) throw new Error('Flux settings bridge did not become ready');
    const keys = ['lineLength','lineWidth','lineFadeOffset','variance','gridSpacing','viscosity','velocityDissipation','diffusionIterations','pressureIterations','noiseStrength','noise1Scale','noise1Strength','noise1Speed','noise2Scale','noise2Strength','noise2Speed','noise3Scale','noise3Strength','noise3Speed'];
    // Apply Elm settings before activating the palette. Keep v18's image-mode lock.
    let advanced = 'not-ready';
    for (let attempt = 0; attempt < 200 && advanced === 'not-ready'; attempt++) {
      advanced = window.__flooxfluidApplyAdvancedSettings(keys.map(k => cfg.advanced[k]));
      if (advanced === 'not-ready') await wait(25);
    }
    if (advanced !== 'ok') throw new Error('Advanced controls unavailable: ' + advanced);
    if (cfg.colorMode === 'Dynamic Album Art') {
      await window.__flooxfluidDynamicAlbumArtReady;
    } else if (cfg.colorMode === 'Transitions Palette') {
      window.__flooxfluidConfigureTransitionsPalette({changeMinutes: cfg.changeMinutes, randomOrder: cfg.randomOrder, activePaletteIds: cfg.enabledPalettes, customOrder: cfg.paletteOrder, transitionSeconds: cfg.transitionSeconds, colorCount: cfg.transitionColorCount ?? cfg.artworkColorCount});
      window.__flooxfluidSetTransitionsPaletteDisplayMode(cfg.transitionDisplayMode.toLowerCase(), cfg.displaySlot);
      window.__flooxfluidEnableTransitionsPalette();
    } else {
      await window.__flooxfluidFluxSetImageMode('colors/' + cfg.colorMode.toLowerCase() + '.png');
    }
    if (cfg.diagnosticLogging) {
      const script = document.createElement('script'); script.src = 'debug-probe.js'; document.head.appendChild(script);
    }
    return 'ready';
  })().catch(error => { console.error('[Windows settings]', error); return 'error'; });
})();
