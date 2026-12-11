(() => {
  const DEFAULT_RANGES = 19;

  function getRanges() {
    // Flux's own Controls page uses native range inputs in the exact order
    // shown by the Controls UI. Dispatching input/change keeps this on Flux's
    // real Elm settings event path instead of maintaining a parallel renderer.
    const panel = document.getElementById('controls-panel');
    const scope = panel || document;
    return Array.from(scope.querySelectorAll('input[type="range"]'));
  }

  window.__flooxfluidApplyAdvancedSettings = function(values) {
    const ranges = getRanges();
    if (ranges.length < DEFAULT_RANGES) return 'not-ready';
    if (!Array.isArray(values) || values.length !== DEFAULT_RANGES) return 'bad-values';

    values.forEach((raw, index) => {
      const range = ranges[index];
      if (!range) return;
      const min = Number.isFinite(parseFloat(range.min)) ? parseFloat(range.min) : 0;
      const max = Number.isFinite(parseFloat(range.max)) ? parseFloat(range.max) : 100;
      const value = Math.max(min, Math.min(max, Number(raw)));
      range.value = String(value);
      range.dispatchEvent(new Event('input', { bubbles: true }));
      range.dispatchEvent(new Event('change', { bubbles: true }));
    });

    return 'ok';
  };
})();
