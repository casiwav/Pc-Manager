(() => {
  // The liquid metal is a pre-rendered film: the browser only plays it, so scrolling never waits for it.
  // Its first frame is the CSS background, which is also what stays with reduced motion or data saving.
  const films = [...document.querySelectorAll('[data-film]')].map(box => ({ box, video: box.querySelector('video'), near: false }));
  const tall = matchMedia('(max-aspect-ratio: 4/5)');
  const calm = matchMedia('(prefers-reduced-motion: reduce)');
  const button = document.querySelector('.motion');
  let playing = !calm.matches && !navigator.connection?.saveData;

  const load = f => {
    const src = `/assets/film/${tall.matches && f.box.dataset.tall || f.box.dataset.film}.mp4`;
    if (f.video.getAttribute('src') !== src) { f.box.classList.remove('on'); f.video.src = src; }
  };
  const update = f => {
    if (!playing || !f.near || document.hidden) return f.video.pause();
    load(f); f.video.play().catch(() => {});
  };
  const all = () => films.forEach(update);
  if (films.length && 'IntersectionObserver' in window) {
    const seen = new IntersectionObserver(entries => entries.forEach(e => {
      const f = films.find(f => f.box === e.target); f.near = e.isIntersecting; update(f);
    }), { rootMargin: '200px' });
    films.forEach(f => { f.video.addEventListener('playing', () => f.box.classList.add('on')); seen.observe(f.box); });
    // Opening a film takes the decoder a moment, so the later ones are opened before anyone scrolls to them
    const early = () => setTimeout(() => { if (playing) films.forEach(f => { f.video.preload = 'auto'; load(f); }); }, 600);
    if (document.readyState === 'complete') early(); else addEventListener('load', early);
    document.addEventListener('visibilitychange', all); tall.addEventListener('change', all);
    if (button) {
      const stop = button.textContent, label = () => { button.textContent = playing ? stop : button.dataset.play; };
      button.addEventListener('click', () => { playing = !playing; label(); all(); });
      calm.addEventListener('change', () => { playing = !calm.matches; label(); all(); });
      label(); button.hidden = false;
    }
  }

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
