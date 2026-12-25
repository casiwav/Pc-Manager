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
        piece.worker.onmessage = ({ data }) => { home.classList.toggle('live', data === 'on'); if (data === 'off') { piece.failed = true; piece.worker.terminate(); piece.worker = null; canvas.remove(); idle(); } };
        piece.worker.onerror = () => piece.worker?.onmessage({ data: 'off' });
        tell({ canvas: view, scene: box.dataset.metal, logo: box.dataset.logo, bevel: box.dataset.bevel, env: box.dataset.env }, [view]);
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

  // Nothing left that could move: no button to stop it
  const idle = () => { if (button && nave.failed && pieces.every(p => p.failed)) button.hidden = true; };

  // The church: one canvas behind the whole page. The scroll position tells it at which section the camera stands.
  const church = able && document.querySelector('.church'), nave = { worker: null, tell(m, move) { this.worker?.postMessage(m, move); } };
  if (church) {
    const parts = [...document.querySelectorAll('[data-stop]')]; let at = [], last = -1, later = 0;
    const where = y => { let i = 0; while (i < at.length - 2 && y > at[i + 1]) i++; return i + Math.min(1, Math.max(0, (y - at[i])/Math.max(1, at[i + 1] - at[i]))); };
    const follow = () => { const p = where(scrollY); if (Math.abs(p - last) > 1e-4) nave.tell({ at: last = p }); };
    const measure = () => {
      const vh = innerHeight, end = document.documentElement.scrollHeight - vh, tops = parts.map(p => p.getBoundingClientRect().top + scrollY);
      at = parts.map((p, i) => i ? Math.min(end, tops[i] + (p.offsetHeight - vh)/2) : 0);
      const stops = parts.map((p, i) => {
        const spot = p.querySelector('.spot'), pin = p.querySelector('.pin'); if (!spot) return { name: p.dataset.stop };
        const s = spot.getBoundingClientRect(), held = pin && getComputedStyle(pin).position === 'sticky', from = held ? pin.getBoundingClientRect().top : at[i] - scrollY, slide = i ? 0 : new DOMMatrix(getComputedStyle(p.querySelector('.hero-in')).transform).m42;
        return { name: p.dataset.stop, spot: { x: s.left, y: s.top - from - slide, w: s.width, h: s.height } };
      });
      nave.tell({ size: { w: church.clientWidth, h: church.clientHeight, dpr: Math.min(devicePixelRatio || 1, 2), stops, at: last = where(scrollY) } });
    };
    nave.run = () => {
      if (playing && !nave.worker && !nave.failed) {
        const canvas = document.createElement('canvas'), d = church.dataset; church.append(canvas); const view = canvas.transferControlToOffscreen(); nave.worker = new Worker(d.engine);
        nave.worker.onmessage = ({ data }) => { church.classList.toggle('on', data === 'on'); document.body.classList.toggle('standing', data === 'on'); if (data === 'off') { nave.failed = true; nave.worker.terminate(); nave.worker = null; canvas.remove(); idle(); } };
        nave.worker.onerror = () => nave.worker?.onmessage({ data: 'off' });
        nave.tell({ canvas: view, files: { nave: d.nave, relics: d.relics, env: d.env, bay: d.bay, end: d.end, logo: d.logo } }, [view]); measure();
        const again = () => { clearTimeout(later); later = setTimeout(measure, 120); };
        new ResizeObserver(again).observe(church); new ResizeObserver(again).observe(document.body); document.fonts?.ready.then(again); addEventListener('load', again);
        addEventListener('scroll', follow, { passive: true });
      }
      nave.tell({ run: playing && !document.hidden });
    };
  }

  // The app's themes colour the light, and the still picture where nothing is drawn live
  const themes = document.querySelectorAll('[data-tint]');
  themes.forEach(b => b.addEventListener('click', () => {
    themes.forEach(o => o.setAttribute('aria-pressed', o === b));
    const tint = b.dataset.tint.split(' ').map(Number), most = Math.max(...tint); nave.tell({ tint }); pieces.forEach(p => p.tell({ tint }));
    const still = document.querySelector('.church').style; still.backgroundBlendMode = 'multiply'; still.backgroundColor = `rgb(${tint.map(x => Math.round(255*x/most))})`;
  }));

  if (pieces.length) {
    const runAll = () => { nave.run?.(); pieces.forEach(p => p.run()); };
    // Preparing a piece keeps the graphics card busy for a moment, so it happens before anyone scrolls to it
    const prepare = () => { nave.run?.(); pieces.forEach((p, i) => setTimeout(() => p.run(true), 350 + i*350)); };
    if (document.readyState === 'complete') prepare(); else addEventListener('load', prepare);
    const seen = new IntersectionObserver(entries => entries.forEach(e => { const p = pieces.find(p => p.box === e.target); p.near = e.isIntersecting; p.run(); }), { rootMargin: '60px' });
    pieces.forEach(p => seen.observe(p.box));
    // The pointer is read once per picture; the metal answers wherever it is over the section, words included
    let point = null, asked = 0;
    const over = () => { asked = 0; nave.tell({ pointer: [point.clientX, point.clientY] }); for (const p of pieces) if (p.near && p.worker) { const [x, y] = p.at(point), b = p.box; p.tell(x > -40 && y > -10 && x < b.clientWidth + 40 && y < b.clientHeight + 10 ? { pointer: [x, y] } : { leave: true }); } };
    const follow = e => { point = { clientX: e.clientX, clientY: e.clientY }; asked ||= requestAnimationFrame(over); };
    const leave = () => { nave.tell({ leave: true }); pieces.forEach(p => p.tell({ leave: true })); };
    addEventListener('pointermove', e => { if (e.pointerType !== 'touch') follow(e); }, { passive: true });
    addEventListener('touchmove', e => follow(e.touches[0]), { passive: true });
    addEventListener('pointerdown', e => { follow(e); if (!e.target.closest('a,button,dl,.window,.altar,footer')) nave.tell({ press: [e.clientX, e.clientY] }); for (const p of pieces) if (p.near && p.worker && (p.box.contains(e.target) || p.box.parentNode.contains(e.target) && !e.target.closest('a,button,dl'))) { const at = p.at(e); if (at[0] >= 0 && at[0] <= p.box.clientWidth) p.tell({ press: at }); } }, { passive: true });
    addEventListener('touchend', leave, { passive: true }); addEventListener('touchcancel', leave, { passive: true });
    document.documentElement.addEventListener('pointerleave', leave);
    addEventListener('scroll', () => { if (point) asked ||= requestAnimationFrame(over); }, { passive: true });
    document.addEventListener('visibilitychange', runAll);
    if (button) {
      const stop = button.title, label = () => { button.title = playing ? stop : button.dataset.play; button.setAttribute('aria-label', button.title); button.classList.toggle('off', !playing); };
      button.addEventListener('click', () => { playing = !playing; label(); runAll(); });
      calm.addEventListener('change', () => { playing = !calm.matches; label(); runAll(); });
      label(); button.hidden = false;
    }
  }

  const stage = document.querySelector('.app');
  if (stage) addEventListener('load', () => {
    const box = document.createElement('div'), copy = stage.cloneNode(true); box.className = 'rehearsal'; box.inert = true; box.setAttribute('aria-hidden', 'true');
    copy.removeAttribute('id'); copy.removeAttribute('data-stop'); box.append(copy); document.body.append(box); setTimeout(() => box.remove(), 900);
  });

  // The screens of the app
  const tabs = document.querySelectorAll('[data-show]'), screen = document.querySelector('.window img');
  tabs.forEach(b => {
    const early = () => { new Image().src = b.dataset.show; };
    b.addEventListener('pointerenter', early, { once: true }); b.addEventListener('focus', early, { once: true });
    b.addEventListener('click', () => { tabs.forEach(o => o.setAttribute('aria-pressed', o === b)); screen.src = b.dataset.show; screen.alt = b.dataset.alt; });
  });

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
