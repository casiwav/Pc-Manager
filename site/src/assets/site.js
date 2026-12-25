(() => {
  // Liquid metal: each piece is drawn by its own worker (liquid.js), only while it is on screen.
  // Without WebGL, with reduced motion or with data saving, the still picture behind it stays.
  const calm = matchMedia('(prefers-reduced-motion: reduce)'), button = document.querySelector('.motion');
  const able = 'OffscreenCanvas' in window && 'transferControlToOffscreen' in HTMLCanvasElement.prototype && 'IntersectionObserver' in window;
  let playing = !calm.matches && !navigator.connection?.saveData;

  const pieces = able ? [...document.querySelectorAll('[data-metal]')].map(box => {
    const piece = { box, near: false, worker: null }, home = box.parentNode, spot = home.querySelector('.spot'), words = home.querySelector('.words'), end = home.querySelector('.meta');
    const tell = (message, move) => piece.worker?.postMessage(message, move);
    const measure = () => {
      const b = box.getBoundingClientRect(), slide = document.querySelector('.hero-in'), shift = slide && home.contains(slide) ? new DOMMatrix(getComputedStyle(slide).transform).m42 : 0;
      const rect = (first, last = first) => { const f = first.getBoundingClientRect(), l = last.getBoundingClientRect(), x = Math.min(f.left, l.left); return { x: x - b.left, y: f.top - b.top - shift, w: Math.max(f.right, l.right) - x, h: l.bottom - f.top }; };
      return { w: b.width, h: b.height, dpr: Math.min(devicePixelRatio || 1, 2), spot: rect(spot), text: rect(words, end ?? words) };
    };
    piece.run = early => {
      if (playing && (piece.near || early === true) && !piece.worker && !piece.failed) {
        const canvas = document.createElement('canvas'); box.append(canvas);
        const view = canvas.transferControlToOffscreen(); piece.worker = new Worker(box.dataset.engine);
        piece.worker.onmessage = ({ data }) => { home.classList.toggle('live', data === 'on'); if (data === 'off') { piece.failed = true; piece.worker.terminate(); piece.worker = null; canvas.remove(); if (pieces.every(p => p.failed) && button) button.hidden = true; } };
        piece.worker.onerror = () => piece.worker?.onmessage({ data: 'off' });
        tell({ canvas: view, scene: box.dataset.metal, logo: box.dataset.logo, bevel: box.dataset.bevel }, [view]);
        const fit = () => tell({ size: measure() }); let later = 0;
        new ResizeObserver(() => { clearTimeout(later); later = setTimeout(fit, later ? 120 : 0); }).observe(box);
        if (spot.complete === false) spot.addEventListener('load', fit);
        document.fonts?.ready.then(fit);
      }
      tell({ run: playing && piece.near && !document.hidden });
    };
    piece.at = e => { const b = box.getBoundingClientRect(); return [e.clientX - b.left, e.clientY - b.top]; };
    piece.tell = tell;
    return piece;
  }) : [];

  if (pieces.length) {
    const runAll = () => pieces.forEach(p => p.run());
    // Preparing a piece keeps the graphics card busy for a moment, so it happens before anyone scrolls to it
    const prepare = () => pieces.forEach((p, i) => setTimeout(() => p.run(true), 500 + i*350));
    if (document.readyState === 'complete') prepare(); else addEventListener('load', prepare);
    const seen = new IntersectionObserver(entries => entries.forEach(e => { const p = pieces.find(p => p.box === e.target); p.near = e.isIntersecting; p.run(); }), { rootMargin: '60px' });
    pieces.forEach(p => seen.observe(p.box));
    // The pointer is read once per picture; the metal answers wherever it is over the section, words included
    let point = null, asked = 0;
    const over = () => { asked = 0; for (const p of pieces) if (p.near && p.worker) { const [x, y] = p.at(point), b = p.box; p.tell(x > -40 && y > -10 && x < b.clientWidth + 40 && y < b.clientHeight + 10 ? { pointer: [x, y] } : { leave: true }); } };
    const follow = e => { point = { clientX: e.clientX, clientY: e.clientY }; asked ||= requestAnimationFrame(over); };
    const leave = () => pieces.forEach(p => p.tell({ leave: true }));
    addEventListener('pointermove', e => { if (e.pointerType !== 'touch') follow(e); }, { passive: true });
    addEventListener('touchmove', e => follow(e.touches[0]), { passive: true });
    addEventListener('pointerdown', e => { follow(e); for (const p of pieces) if (p.near && p.worker && (p.box.contains(e.target) || p.box.parentNode.contains(e.target) && !e.target.closest('a,button,dl'))) { const at = p.at(e); if (at[0] >= 0 && at[0] <= p.box.clientWidth) p.tell({ press: at }); } }, { passive: true });
    addEventListener('touchend', leave, { passive: true }); addEventListener('touchcancel', leave, { passive: true });
    document.documentElement.addEventListener('pointerleave', leave);
    addEventListener('scroll', () => { if (point) asked ||= requestAnimationFrame(over); }, { passive: true });
    document.addEventListener('visibilitychange', runAll);
    if (button) {
      const stop = button.textContent, label = () => { button.textContent = playing ? stop : button.dataset.play; };
      button.addEventListener('click', () => { playing = !playing; label(); runAll(); });
      calm.addEventListener('change', () => { playing = !calm.matches; label(); runAll(); });
      label(); button.hidden = false;
    }
  }

  // Plates of the app: their chrome edge catches the light where the pointer is
  if (matchMedia('(hover: hover)').matches) for (const plate of document.querySelectorAll('.plate')) plate.addEventListener('pointermove', e => {
    const b = plate.getBoundingClientRect(); plate.style.setProperty('--x', e.clientX - b.left + 'px'); plate.style.setProperty('--y', e.clientY - b.top + 'px');
  }, { passive: true });

  for (const b of document.querySelectorAll('[data-copy]')) b.addEventListener('click', async () => {
    const label = b.textContent;
    try { await navigator.clipboard.writeText(document.getElementById(b.dataset.copy).textContent); b.textContent = b.dataset.done; setTimeout(() => b.textContent = label, 1600); }
    catch { getSelection().selectAllChildren(document.getElementById(b.dataset.copy)); }
  });

  // Same-origin file the server refreshes from GitHub, so a new release shows up without a redeploy
  const slots = document.querySelectorAll('[data-v]');
  if (slots.length) fetch('/release.json').then(r => r.ok ? r.json() : null).then(r => {
    if (!r || !/^[\d.]+$/.test(r.version)) return;
    const v = { version: 'v' + r.version, size: Math.round(r.size / 1e6), sha256: r.sha256 };
    slots.forEach(s => { s.textContent = v[s.dataset.v]; });
  }).catch(() => {});
})();
