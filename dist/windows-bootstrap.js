(() => {
  'use strict';
  const cfg = window.__flooxfluidWindowsSettings || {};
  const send = message => { try { window.chrome?.webview?.postMessage(message); } catch (_) {} };
  const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
  const scripts = ['index.js', 'now-playing.js', 'dynamic-palette.js', 'advanced-settings.js', 'transition-palette.js', 'windows-settings.js'];

  const stableSize = async () => {
    let last = '';
    for (let attempt = 1; attempt <= 30; attempt++) {
      const rect = document.querySelector('#canvas').getBoundingClientRect();
      const scale = window.devicePixelRatio;
      const width = Math.round(rect.width * scale), height = Math.round(rect.height * scale);
      const matches = width > 0 && height > 0 && Number.isFinite(scale) && scale > 0 &&
        Math.abs(rect.width - innerWidth) <= 1 && Math.abs(rect.height - innerHeight) <= 1 &&
        (!cfg.viewportScale || Math.abs(cfg.viewportScale - scale) < .02) &&
        (cfg.isPreview || ((!cfg.viewportWidth || Math.abs(width - cfg.viewportWidth) <= 3) &&
                           (!cfg.viewportHeight || Math.abs(height - cfg.viewportHeight) <= 3)));
      const sample = width + 'x' + height + '@' + scale;
      if (cfg.diagnosticLogging) send('[VIEWPORT] attempt ' + attempt + ': ' + sample + '; expected ' + cfg.viewportWidth + 'x' + cfg.viewportHeight + '@' + cfg.viewportScale + '; match=' + matches);
      if (matches && last === sample) { if (cfg.diagnosticLogging) send('[VIEWPORT] PASS ' + sample); return; }
      last = matches ? sample : '';
      await wait(50);
    }
    throw new Error('Renderer viewport did not stabilize; Flux was not loaded');
  };

  (async () => {
    document.documentElement.classList.toggle('flooxfluid-hide-cursor', cfg.hideMousePointer === true);
    await stableSize();
    if (cfg.diagnosticLogging) send('[CURSOR] preview=' + Boolean(cfg.isPreview) +
      '; setting=' + Boolean(cfg.hideMousePointer) + '; canvas=' + getComputedStyle(document.querySelector('#canvas')).cursor);
    for (const src of scripts) {
      await new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = src;
        script.onload = resolve;
        script.onerror = () => reject(new Error('Could not load ' + src));
        document.head.appendChild(script);
      });
    }
  })().catch(error => send('[VIEWPORT-FAIL] ' + error.message));
})();
