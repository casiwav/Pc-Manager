(() => {
  document.documentElement.classList.add('js');

  // Feature tabs: every panel is in the page without JS, this only folds them
  const tabs = [...document.querySelectorAll('[role=tab]')];
  const show = i => tabs.forEach((t, n) => {
    const on = n === i;
    t.setAttribute('aria-selected', on); t.tabIndex = on ? 0 : -1;
    document.getElementById(t.getAttribute('aria-controls')).hidden = !on;
  });
  tabs.forEach((t, i) => {
    t.addEventListener('click', () => show(i));
    t.addEventListener('keydown', e => {
      const step = { ArrowRight: 1, ArrowLeft: -1 }[e.key];
      if (!step) return;
      const n = (i + step + tabs.length) % tabs.length;
      show(n); tabs[n].focus(); e.preventDefault();
    });
  });
  if (tabs.length) show(0);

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
