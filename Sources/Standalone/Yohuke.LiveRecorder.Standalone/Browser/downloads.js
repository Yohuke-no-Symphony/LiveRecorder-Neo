(token => {
  if (window !== top || window.ylrDesktopDownloads) return;
  const files = new Map();
  const write = message => window.invokeCSharpAction(JSON.stringify({ ...message, token }));
  const mounted = document.getElementById('app');
  if (mounted) {
    const watchTheme = () => {
      const root = mounted.querySelector('.v-application');
      if (!root) return false;
      const report = () => {
        if (root.classList.contains('v-theme--night') || root.classList.contains('v-theme--day')) {
          write({ kind: 'appearance', dark: root.classList.contains('v-theme--night') });
        }
      };
      report();
      new MutationObserver(report).observe(root, { attributes: true, attributeFilter: ['class'] });
      return true;
    };
    if (!watchTheme()) {
      const mounting = new MutationObserver(() => { if (watchTheme()) mounting.disconnect(); });
      mounting.observe(mounted, { childList: true });
    }
  }
  document.addEventListener('click', event => {
    const anchor = event.target instanceof Element && event.target.closest('a[href]');
    if (!anchor) return;
    const url = new URL(anchor.href, location.href);
    if (url.origin === location.origin && url.protocol === location.protocol
        && /^\/api\/(?:sessions\/[^/]+\/segments\/[^/]+\/download|clips\/[^/]+(?:\/share\/[^/]+)?\/download|jobs\/[^/]+\/outputs\/\d+)$/.test(url.pathname)) {
      event.preventDefault();
      write({ kind: 'url', href: url.href });
      return;
    }
    if (!anchor.hasAttribute('download') || !anchor.href.startsWith('blob:' + location.origin + '/')) return;
    event.preventDefault();
    const id = crypto.randomUUID();
    const name = anchor.download;
    fetch(anchor.href)
      .then(response => response.blob())
      .then(blob => {
        files.set(id, blob);
        write({ kind: 'file', id, name, size: blob.size });
      })
      .catch(() => write({ kind: 'error', id }));
  }, true);
  window.ylrDesktopDownloads = {
    pull(id, offset, count) {
      const blob = files.get(id);
      if (!blob) { write({ kind: 'error', id }); return; }
      const reader = new FileReader();
      reader.onload = () => write({ kind: 'chunk', id, offset, data: reader.result.split(',')[1] });
      reader.onerror = () => write({ kind: 'error', id });
      reader.readAsDataURL(blob.slice(offset, offset + count));
    },
    release(id) { files.delete(id); }
  };
})
