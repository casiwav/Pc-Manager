(() => {
  // The church: one canvas behind the whole page, drawn by a worker (church.js), so scrolling never waits for it. The scroll
  // position tells it at which section the camera stands. Until it is ready the page is dark, with the name; then the light comes up.
  // Without WebGL, with reduced motion or with data saving, a still picture takes its place (body.still).
  const calm = matchMedia('(prefers-reduced-motion: reduce)'), button = document.querySelector('.motion'), church = document.querySelector('.church');
  const able = church && 'OffscreenCanvas' in window && 'transferControlToOffscreen' in HTMLCanvasElement.prototype;
  let playing = !calm.matches && !navigator.connection?.saveData, worker = null, failed = false;
  const fallback = () => { if (!document.body.classList.contains('standing')) document.body.classList.add('still'); };
  if (!able || !playing) fallback();
  const tell = (message, move) => worker?.postMessage(message, move);
  if (able) {
    const parts = [...document.querySelectorAll('[data-stop]')]; let at = [], last = -1, later = 0;
    const where = y => { let i = 0; while (i < at.length - 2 && y > at[i + 1]) i++; return i + Math.min(1, Math.max(0, (y - at[i])/Math.max(1, at[i + 1] - at[i]))); };
    const follow = () => { const y = scrollY; if (y !== last) tell({ at: where(last = y), y }); };
    const measure = () => {
      const vh = innerHeight, end = document.documentElement.scrollHeight - vh, tops = parts.map(p => p.getBoundingClientRect().top + scrollY), still = p => { const q = p.querySelector('.pin'); return !!q && getComputedStyle(q).position === 'sticky'; };
      at = parts.map((p, i) => i === parts.length - 1 && still(p) ? end : i ? Math.min(end, tops[i] + (p.offsetHeight - vh)/2) : 0);   // the last picture is complete exactly where the page ends
      const stops = parts.map((p, i) => {                 // boxes as they lie on the screen while the camera stands at the section
        const pin = p.querySelector('.pin'), held = still(p), from = held ? pin.getBoundingClientRect().top : at[i] - scrollY;
        const box = (q, slid) => { const e = p.querySelector(q); if (!e || !e.offsetWidth) return; const b = e.getBoundingClientRect(), s = slid && p.querySelector(slid); return { x: b.left, y: b.top - from - (s ? new DOMMatrix(getComputedStyle(s).transform).m42 : 0), w: b.width, h: b.height }; };
        const screen = box('[data-screen] img', '.say'); if (screen) screen.url = p.querySelector('[data-screen]').dataset.screen;
        return { name: p.dataset.stop, top: at[i], hold: held ? (p.offsetHeight - vh)/(i === parts.length - 1 ? 1 : 2) : 0, spot: box('.spot'), text: box('.words') ?? box('.say', '.say'), screen };
      });
      tell({ size: { w: church.clientWidth, h: church.clientHeight, dpr: Math.min(devicePixelRatio || 1, 2), stops, at: where(last = scrollY), y: scrollY } });
    };
    const run = () => {
      if (!playing) fallback();
      if (playing && !worker && !failed) {
        const canvas = document.createElement('canvas'), { engine, ...files } = church.dataset; church.append(canvas); const view = canvas.transferControlToOffscreen(); worker = new Worker(engine);
        worker.onmessage = ({ data }) => { church.classList.toggle('on', data === 'on'); document.body.classList.toggle('standing', data === 'on'); if (data === 'off') { fallback(); failed = true; worker.terminate(); worker = null; canvas.remove(); if (button) button.hidden = true; } };
        setTimeout(fallback, 12000); worker.onerror = () => worker?.onmessage({ data: 'off' });
        tell({ canvas: view, files }, [view]); measure();
        const again = () => { clearTimeout(later); later = setTimeout(measure, 120); };
        new ResizeObserver(again).observe(church); new ResizeObserver(again).observe(document.body); document.fonts?.ready.then(again); addEventListener('load', again); document.addEventListener('load', e => { if (e.target.closest?.('.shard')) again(); }, true);
        addEventListener('scroll', follow, { passive: true });
      }
      tell({ run: playing && !document.hidden });
    };
    requestAnimationFrame(() => setTimeout(run));          // right after the first picture of the page
    // The pointer is read once per picture
    let point = null, asked = 0;
    const over = () => { asked = 0; tell({ pointer: point }); }, touch = e => { point = [e.clientX, e.clientY]; asked ||= requestAnimationFrame(over); }, leave = () => tell({ leave: true });
    addEventListener('pointermove', e => { if (e.pointerType !== 'touch') touch(e); }, { passive: true });
    addEventListener('touchmove', e => touch(e.touches[0]), { passive: true });
    addEventListener('pointerdown', e => { touch(e); if (!e.target.closest('a,button,dl,.window,.hash,footer')) tell({ press: [e.clientX, e.clientY] }); }, { passive: true });
    addEventListener('touchend', leave, { passive: true }); addEventListener('touchcancel', leave, { passive: true });
    document.documentElement.addEventListener('pointerleave', leave);
    document.addEventListener('visibilitychange', run);
    if (button) {
      const stop = button.title, label = () => { button.title = playing ? stop : button.dataset.play; button.setAttribute('aria-label', button.title); button.classList.toggle('off', !playing); };
      button.addEventListener('click', () => { playing = !playing; label(); run(); });
      calm.addEventListener('change', () => { playing = !calm.matches; label(); run(); });
      label(); button.hidden = false;
    }
  }

  // The app's themes colour the light, and the still picture where nothing is drawn live
  const themes = document.querySelectorAll('[data-tint]');
  themes.forEach(b => b.addEventListener('click', () => {
    themes.forEach(o => o.setAttribute('aria-pressed', o === b));
    const tint = b.dataset.tint.split(' ').map(Number), most = Math.max(...tint); tell({ tint });
    const still = church.style; still.backgroundBlendMode = 'multiply'; still.backgroundColor = `rgb(${tint.map(x => Math.round(255*x/most))})`;
  }));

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
