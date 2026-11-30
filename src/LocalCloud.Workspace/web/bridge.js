(function () {
  'use strict';
  const host = window.chrome.webview;
  const post = (type, data) => host.postMessage(Object.assign({ type }, data));
  const lib = window['dockview-core'];
  const hosts = new Map();
  let labels = { close: 'Close {0}' };
  const tabs = new Set();
  let queued = false;
  let restoring = false;

  class Panel {
    constructor(id) {
      this.element = document.createElement('div');
      this.element.style.cssText = 'height:100%;width:100%';
      this.id = id;
      hosts.set(id, this.element);
      this.observer = new ResizeObserver(report);
      this.observer.observe(this.element);
    }
    init() {}
    dispose() { this.observer.disconnect(); hosts.delete(this.id); settle(); }
  }

  class Tab {
    constructor() {
      tabs.add(this);
      this.element = document.createElement('div');
      this.element.className = 'lc-tab';
      this.label = document.createElement('span');
      this.button = document.createElement('button');
      this.button.className = 'lc-close';
      this.button.textContent = '×';
      this.element.append(this.label, this.button);
    }
    // The close button's words follow the language and wording sent by the native side.
    relabel() {
      const text = labels.close.replace('{0}', this.title || '');
      this.button.setAttribute('aria-label', text);
      this.button.title = text;
    }
    dispose() { tabs.delete(this); }
    init(params) {
      this.title = params.title;
      const show = (title) => {
        this.title = title;
        this.label.textContent = title || '';
        this.relabel();
      };
      show(params.title);
      params.api.onDidTitleChange((e) => show(e.title));
      this.button.addEventListener('pointerdown', (e) => e.stopPropagation());
      this.button.addEventListener('click', (e) => {
        e.stopPropagation();
        // The native side decides, so unsaved work is never closed silently.
        post('closeRequest', { id: params.api.id });
      });
    }
  }

  const dock = lib.createDockview(document.getElementById('dock'), {
    theme: { name: 'local-cloud', className: 'lc-theme', gap: 4 },
    dndStrategy: 'pointer',
    createComponent: (o) => new Panel(o.id),
    defaultTabComponent: 'native',
    createTabComponent: () => new Tab(),
  });

  let lastKey = '';
  function snapshot() {
    const panels = [];
    for (const panel of dock.panels) {
      const el = hosts.get(panel.id);
      const visible = !!el && el.isConnected && panel.api.isVisible;
      const r = visible ? el.getBoundingClientRect() : { left: 0, top: 0, width: 0, height: 0 };
      panels.push({ id: panel.id, x: r.left, y: r.top, w: r.width, h: r.height, visible: visible && r.width > 0 && r.height > 0 });
    }
    return { panels, width: innerWidth, height: innerHeight };
  }
  // Posts the rectangles only when something moved, so repeated frames cost nothing.
  function send() {
    const s = snapshot();
    const key = JSON.stringify(s);
    if (key === lastKey) return;
    lastKey = key;
    post('rects', s);
  }
  function report() {
    if (queued) return;
    queued = true;
    requestAnimationFrame(() => { queued = false; send(); });
  }
  // Dockview attaches and sizes a newly shown panel a frame after it announces the change, so one report can describe
  // the previous tab. Report now, on the next frames and once more shortly after, and let identical frames cost nothing.
  function settle() {
    send();
    let frames = 0;
    const step = () => { send(); if (++frames < 4) requestAnimationFrame(step); };
    requestAnimationFrame(step);
    setTimeout(send, 90);
  }

  let layoutTimer = 0;
  dock.onDidLayoutChange(() => {
    settle();
    if (restoring) return;
    clearTimeout(layoutTimer);
    layoutTimer = setTimeout(() => post('layout', { layout: JSON.stringify(dock.toJSON()) }), 250);
  });
  dock.onDidActivePanelChange(() => { post('active', { id: dock.activePanel ? dock.activePanel.id : null }); settle(); });
  new ResizeObserver(report).observe(document.getElementById('dock'));

  // Any press that starts on dock chrome may become a drag or a splitter move,
  // so native panes step aside until it ends.
  let pressed = false;
  const end = () => { if (pressed) { pressed = false; post('interaction', { active: false }); report(); } };
  addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || !(e.target instanceof Element)) return;
    if (e.target.closest('.lc-close')) return;
    if (!e.target.closest('.dv-tab,.dv-sash,.dv-void-container,.dv-resize-container')) return;
    pressed = true;
    post('interaction', { active: true });
  }, true);
  for (const name of ['pointerup', 'pointercancel', 'blur']) addEventListener(name, () => setTimeout(end, 0), true);

  const commands = {
    open(m) {
      const existing = dock.getPanel(m.id);
      if (existing) { existing.api.setActive(); return; }
      const options = { id: m.id, component: 'native', title: m.title };
      const reference = m.reference && dock.getPanel(m.reference);
      if (reference) options.position = { referencePanel: m.reference, direction: m.direction || 'within' };
      dock.addPanel(options);
      settle();
    },
    activate(m) { const p = dock.getPanel(m.id); if (p) p.api.setActive(); },
    close(m) { const p = dock.getPanel(m.id); if (p) p.api.close(); settle(); },
    title(m) { const p = dock.getPanel(m.id); if (p) p.api.setTitle(m.title); },
    theme(m) { for (const k of Object.keys(m.colors)) document.documentElement.style.setProperty('--' + k, m.colors[k]); },
    labels(m) { labels = Object.assign(labels, m.values); for (const t of tabs) t.relabel(); },
    restore(m) {
      restoring = true;
      try {
        dock.fromJSON(JSON.parse(m.layout));
        post('restored', { ok: true, ids: dock.panels.map((p) => p.id) });
      } catch (error) {
        dock.clear();
        post('restored', { ok: false, ids: [], error: String(error && error.message) });
      }
      restoring = false;
      settle();
    },
    snapshot() { post('layout', { layout: JSON.stringify(dock.toJSON()) }); },
  };
  host.addEventListener('message', (e) => { const f = commands[e.data.type]; if (f) f(e.data); });
  post('ready', {});
})();

// Files dropped over the web layer never reach WPF, so small JSON files are read here and handed to the native side.
(function () {
  'use strict';
  const host = window.chrome.webview;
  window.addEventListener('dragover', (e) => { if (e.dataTransfer && e.dataTransfer.types.includes('Files')) e.preventDefault(); });
  window.addEventListener('drop', (e) => {
    if (!e.dataTransfer || !e.dataTransfer.files.length) return;
    e.preventDefault();
    const file = e.dataTransfer.files[0];
    if (file.size > 2 * 1024 * 1024) { host.postMessage({ type: 'fileDrop', name: file.name, tooLarge: true }); return; }
    file.arrayBuffer().then((buffer) => {
      let binary = ''; const bytes = new Uint8Array(buffer);
      for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
      host.postMessage({ type: 'fileDrop', name: file.name, base64: btoa(binary) });
    });
  });
})();
