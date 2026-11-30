(function () {
  'use strict';
  const DATA = JSON.parse(document.getElementById('site-data').textContent);
  const $ = (selector, root) => (root || document).querySelector(selector);
  const el = (tag, attrs, ...children) => {
    const node = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs || {})) {
      if (k === 'class') node.className = v;
      else if (k === 'text') node.textContent = v;
      else if (k.startsWith('on')) node.addEventListener(k.slice(2), v);
      else if (v !== false && v != null) node.setAttribute(k, v === true ? '' : v);
    }
    for (const child of children.flat()) if (child != null) node.append(child);
    return node;
  };

  // ---- stored settings (browser only, always optional) -----------------------------------------
  const store = {
    get(key, fallback) { try { const v = localStorage.getItem('mlc.' + key); return v == null ? fallback : JSON.parse(v); } catch (e) { return fallback; } },
    set(key, value) { try { localStorage.setItem('mlc.' + key, JSON.stringify(value)); } catch (e) { /* storage may be blocked */ } },
    remove(key) { try { localStorage.removeItem('mlc.' + key); } catch (e) { /* storage may be blocked */ } },
  };
  const DEFAULTS = {lang: 'en', theme: 'system', motion: 'full', size: 'medium', workspace: 'on', flags: 'i'};
  let settings = Object.assign({}, DEFAULTS, store.get('settings', {}));
  if (!(navigator.language || '').toLowerCase().startsWith('zh') || store.get('settings', null)) { /* keep chosen or default */ } else settings.lang = 'both';
  const saveSettings = () => store.set('settings', settings);

  // ---- language --------------------------------------------------------------------------------
  const strings = lang => window.I18N[lang] || window.I18N.en;
  const fill = (text, args) => text.replace(/\{(\d+)\}/g, (_, n) => (args[Number(n)] !== undefined ? args[Number(n)] : ''));
  function t(key, ...args) {
    const en = fill(strings('en')[key] || key, args);
    const yue = fill(strings('yue')[key] || en, args);
    if (settings.lang === 'yue') return yue;
    if (settings.lang === 'both' && en !== yue) return en + ' · ' + yue;
    return en;
  }
  // Long text in both-language mode is shown as two lines instead of one run-on sentence.
  function setText(node, key, ...args) {
    node.textContent = '';
    const en = fill(strings('en')[key] || key, args);
    const yue = fill(strings('yue')[key] || en, args);
    if (settings.lang === 'yue') node.textContent = yue;
    else if (settings.lang === 'both' && en !== yue) { node.textContent = en; node.append(el('span', {class: 'alt', lang: 'yue', text: yue})); }
    else node.textContent = en;
  }
  const pick = value => (typeof value === 'string' ? value : (settings.lang === 'yue' && value.yue) ? value.yue : value.en);
  const both = value => (typeof value === 'string' ? [value] : settings.lang === 'both' && value.yue ? [value.en, value.yue] : [pick(value)]);
  function rich(node, value) {
    node.textContent = '';
    const [first, second] = both(value);
    node.append(first);
    if (second) node.append(el('span', {class: 'alt', lang: 'yue', text: second}));
    return node;
  }

  function applyAppearance() {
    const root = document.documentElement;
    if (settings.theme === 'system') root.removeAttribute('data-theme'); else root.setAttribute('data-theme', settings.theme);
    root.setAttribute('data-size', settings.size);
    root.setAttribute('data-motion', settings.motion);
    root.lang = settings.lang === 'yue' ? 'yue-Hant-HK' : 'en';
    document.body.classList.toggle('bilingual', settings.lang === 'both');
  }

  // ---- data helpers ----------------------------------------------------------------------------
  const docs = new Map(DATA.docs.map(d => [d.id, d]));
  const services = new Map(DATA.services.map(s => [s.id, s]));
  const categoryLabel = id => (DATA.categories.find(c => c.id === id) || {label: id}).label;
  const announce = text => { $('#live').textContent = ''; setTimeout(() => { $('#live').textContent = text; }, 30); };
  const copyText = async text => {
    try { await navigator.clipboard.writeText(text); return true; } catch (e) {
      const area = el('textarea', {'aria-hidden': 'true'});
      area.value = text; document.body.append(area); area.select();
      let ok = false; try { ok = document.execCommand('copy'); } catch (err) { ok = false; }
      area.remove(); return ok;
    }
  };
  const docItems = () => DATA.docs.map(d => ({id: d.id, text: d.title + ' ' + d.text}));

  // ---- routing ---------------------------------------------------------------------------------
  function parseRoute() {
    const raw = location.hash.replace(/^#\/?/, '');
    const [pathPart, query] = raw.split('?');
    const [kind = '', id = '', anchor = ''] = pathPart.split('/').map(decodeURIComponent);
    return {kind: kind || 'home', id, anchor, key: kind ? [kind, id].filter(Boolean).join('/') : 'home', query};
  }
  const routeTitle = route => {
    switch (route.kind) {
      case 'home': return t('nav.home');
      case 'walkthroughs': return t('nav.walkthroughs');
      case 'walkthrough': { const w = DATA.walkthroughs.find(x => x.id === route.id); return w ? pick(w.title) : t('docs.notFound'); }
      case 'services': return t('nav.services');
      case 'service': return (services.get(route.id) || {name: t('docs.notFound')}).name;
      case 'tools': return t('nav.tools');
      case 'docs': return route.id ? (docs.get(route.id) || {title: t('docs.notFound')}).title : t('nav.docs');
      case 'search': return t('search.label');
      case 'settings': return t('nav.settings');
      default: return t('docs.notFound');
    }
  };

  // ---- views -----------------------------------------------------------------------------------
  const link = (href, text, cls) => el('a', {href, class: cls || null, text});
  const chip = (kind, text) => el('span', {class: 'chip ' + kind, text});

  function serviceChips(service) {
    return el('div', {class: 'actions'},
      service.status.built ? chip('built', t('svc.hasBuilt')) : chip('unbuilt', t('svc.none')),
      service.status.partial ? chip('partial', t('svc.hasPartial')) : null,
      service.status.unbuilt ? chip('unbuilt', t('svc.hasUnbuilt')) : null);
  }

  function homeView(box) {
    const hero = el('section', {class: 'hero'});
    const h1 = el('h1'); setText(h1, 'home.title');
    const lead = el('p', {class: 'lead'}); setText(lead, 'home.lead');
    const status = el('div', {class: 'notice', role: 'note'}); setText(status, 'home.status');
    const aff = el('p', {class: 'muted'}); setText(aff, 'home.affiliation');
    hero.append(h1, lead, status, aff);
    const tasksTitle = el('h2'); setText(tasksTitle, 'home.tasks');
    const grid = el('div', {class: 'grid'});
    const card = (title, text, href, linkText) => el('article', {class: 'card'}, rich(el('h3'), title), rich(el('p'), text), el('div', {class: 'actions'}, link(href, linkText || t('wt.open'), 'btn primary')));
    for (const w of DATA.walkthroughs) grid.append(card(w.title, w.summary, '#/walkthrough/' + w.id));
    grid.append(card({en: 'Build it yourself', yue: '自己建置'}, {en: 'One script takes a fresh Windows PC to a working build.', yue: '一個指令令全新嘅 Windows 電腦完成建置。'}, '#/docs/guides-build-from-source', t('home.more')));
    const servicesTitle = el('h2'); setText(servicesTitle, 'home.services');
    const servicesLead = el('p', {class: 'muted'}); setText(servicesLead, 'home.servicesLead');
    const serviceGrid = el('div', {class: 'grid'});
    for (const s of DATA.services) serviceGrid.append(el('article', {class: 'card'}, el('h3', {}, link('#/service/' + s.id, s.name)), el('p', {text: s.group}), serviceChips(s)));
    const downloadTitle = el('h2'); setText(downloadTitle, 'home.download');
    const download = el('div', {class: 'card', id: 'download-card'});
    const message = el('p', {role: 'status'});
    download.append(message);
    box.append(hero, tasksTitle, grid, servicesTitle, servicesLead, serviceGrid, downloadTitle, download);
    checkRelease(download, message);
  }

  async function checkRelease(card, message) {
    if (DATA.offline) { setText(message, 'home.dl.offline'); return; }
    setText(message, 'home.dl.checking');
    try {
      const controller = new AbortController();
      const timer = setTimeout(() => controller.abort(), 6000);
      const response = await fetch('https://api.github.com/repos/' + DATA.repository + '/releases/latest', {headers: {Accept: 'application/vnd.github+json'}, signal: controller.signal});
      clearTimeout(timer);
      if (!response.ok) throw new Error('none');
      const release = await response.json();
      const asset = (release.assets || []).find(a => a.name === 'Setup.exe');
      const valid = release && !release.draft && !release.prerelease && asset && /^https:\/\/github\.com\//.test(asset.browser_download_url);
      if (!valid) throw new Error('none');
      setText(message, 'home.dl.found', release.name || release.tag_name);
      const note = el('p', {class: 'muted'}); setText(note, 'home.dl.unsigned');
      card.append(note, link(asset.browser_download_url, t('home.dl.button'), 'btn primary'));
    } catch (e) { setText(message, 'home.dl.none'); }
  }

  function walkthroughsView(box) {
    const h1 = el('h1'); setText(h1, 'wt.title');
    const lead = el('p', {class: 'muted'}); setText(lead, 'wt.lead');
    const grid = el('div', {class: 'grid'});
    for (const w of DATA.walkthroughs) {
      const missing = missingServices(w);
      grid.append(el('article', {class: 'card'}, rich(el('h3'), w.title), rich(el('p'), w.summary),
        el('div', {class: 'actions'}, chip('unbuilt', t('wt.minutes', w.minutes)), missing.length ? chip('partial', t('wt.needs', missing.join(', '))) : null),
        el('div', {class: 'actions'}, link('#/walkthrough/' + w.id, t('wt.open'), 'btn primary'))));
    }
    box.append(h1, lead, grid);
  }
  const missingServices = w => (w.requires || []).filter(id => { const s = services.get(id); return !s || !s.status.built; }).map(id => (services.get(id) || {name: id}).name);

  function walkthroughView(box, route) {
    const w = DATA.walkthroughs.find(x => x.id === route.id);
    if (!w) { box.append(el('p', {text: t('docs.notFound')})); return; }
    const progress = store.get('progress', {});
    let index = Math.min(Math.max(progress[w.id] || 0, 0), w.steps.length - 1);
    const wrap = el('div', {class: 'wt'});
    const h1 = rich(el('h1'), w.title);
    const demo = el('p', {class: 'demo-tag'}); setText(demo, 'wt.demo');
    const missing = missingServices(w);
    const needs = missing.length ? el('div', {class: 'notice', role: 'note'}) : null;
    if (needs) setText(needs, 'wt.needs', missing.join(', '));
    const bar = el('div', {class: 'progress', role: 'progressbar', 'aria-valuemin': '0', 'aria-valuemax': String(w.steps.length)});
    const fillBar = el('span'); bar.append(fillBar);
    const stepBox = el('section', {class: 'step', 'aria-live': 'polite'});
    const back = el('button', {type: 'button'}); const next = el('button', {type: 'button', class: 'primary'}); const reset = el('button', {type: 'button'});
    const counter = el('span', {class: 'muted'});
    const nav = el('div', {class: 'nav-row'}, back, counter, next);
    const saved = el('p', {class: 'muted'}); setText(saved, 'wt.progress');
    let diagram = null;
    if (w.diagram) diagram = buildDiagram(w);
    function paint() {
      const step = w.steps[index];
      stepBox.textContent = '';
      stepBox.append(rich(el('h2', {style: 'margin-top:0'}), step.title), rich(el('p'), step.text));
      if (step.command) {
        const pre = el('pre'); pre.append(el('code', {text: step.command}));
        const copy = el('button', {type: 'button', text: t('wt.copy')});
        copy.addEventListener('click', async () => { const ok = await copyText(step.command); copy.textContent = ok ? t('wt.copied') : t('wt.copy'); setTimeout(() => { copy.textContent = t('wt.copy'); }, 1500); });
        stepBox.append(el('div', {class: 'cmd'}, pre, copy));
      }
      if (step.example) stepBox.append(el('p', {class: 'muted', text: t('wt.exampleLabel')}), el('div', {class: 'example', text: step.example}));
      if (diagram) diagram.highlight(step.node, step.service);
      fillBar.style.width = ((index + 1) / w.steps.length * 100) + '%';
      bar.setAttribute('aria-valuenow', String(index + 1));
      bar.setAttribute('aria-label', t('wt.step', index + 1, w.steps.length));
      counter.textContent = t('wt.step', index + 1, w.steps.length);
      back.textContent = t('wt.back'); next.textContent = index === w.steps.length - 1 ? t('wt.done') : t('wt.next');
      back.disabled = index === 0; reset.textContent = t('wt.reset');
      progress[w.id] = index; store.set('progress', progress);
    }
    back.addEventListener('click', () => { if (index > 0) { index--; paint(); } });
    next.addEventListener('click', () => { if (index < w.steps.length - 1) { index++; paint(); } else { announce(t('wt.done')); } });
    reset.addEventListener('click', () => { index = 0; paint(); });
    wrap.addEventListener('keydown', event => {
      if (event.target.closest('input,textarea,select')) return;
      if (event.key === 'ArrowRight') next.click(); else if (event.key === 'ArrowLeft') back.click();
    });
    const links = el('div', {class: 'actions', style: 'display:flex;gap:10px;flex-wrap:wrap'}, reset, link('#/docs/' + w.article, t('wt.article'), 'btn'), w.tool ? link('#/tools', t('wt.tryTool'), 'btn') : null);
    wrap.append(h1, demo, needs, bar, diagram ? diagram.element : null, stepBox, nav, links, saved);
    box.append(wrap);
    paint();
  }

  function buildDiagram(w) {
    const names = [['client', {en: 'Client', yue: '用戶端'}], ['bucket', {en: 'Bucket', yue: '儲存桶'}], ['function', {en: 'Function', yue: '函式'}], ['logs', {en: 'Logs', yue: '記錄'}]];
    const ns = 'http://www.w3.org/2000/svg';
    const svg = document.createElementNS(ns, 'svg');
    svg.setAttribute('viewBox', '0 0 720 150'); svg.setAttribute('class', 'diagram'); svg.setAttribute('role', 'img');
    svg.setAttribute('aria-label', 'Client to bucket to function to logs');
    const nodes = {};
    names.forEach(([id, label], i) => {
      const g = document.createElementNS(ns, 'g'); g.setAttribute('class', 'node'); g.setAttribute('transform', 'translate(' + (10 + i * 178) + ',30)');
      const rect = document.createElementNS(ns, 'rect'); rect.setAttribute('width', '140'); rect.setAttribute('height', '56'); rect.setAttribute('rx', '12');
      const text = document.createElementNS(ns, 'text'); text.setAttribute('x', '70'); text.setAttribute('y', '34'); text.setAttribute('text-anchor', 'middle'); text.textContent = pick(label);
      g.append(rect, text); svg.append(g); nodes[id] = g;
      if (i < names.length - 1) {
        const arrow = document.createElementNS(ns, 'path'); arrow.setAttribute('class', 'arrow'); arrow.setAttribute('d', 'M' + (150 + i * 178) + ' 58 H' + (186 + i * 178)); svg.append(arrow);
      }
    });
    const status = document.createElementNS(ns, 'text'); status.setAttribute('x', '10'); status.setAttribute('y', '125'); status.setAttribute('class', 'diagram-status');
    svg.append(status);
    const holder = el('figure', {style: 'margin:0'}, svg);
    return {
      element: holder,
      highlight(node, serviceId) {
        for (const [id, g] of Object.entries(nodes)) g.classList.toggle('on', id === node);
        const s = services.get(serviceId);
        status.textContent = s ? s.name + ': ' + (s.status.built ? t('svc.hasBuilt') : t('svc.none')) : '';
      },
    };
  }

  function servicesView(box) {
    const h1 = el('h1'); setText(h1, 'svc.title');
    const lead = el('p', {class: 'muted'}); setText(lead, 'svc.lead');
    const grid = el('div', {class: 'grid'});
    const search = RX.create({scope: 'services', label: t('svc.filter'), placeholder: t('svc.filter'), flags: settings.flags, t});
    const paint = async state => {
      grid.textContent = '';
      const items = DATA.services.map(s => ({id: s.id, text: s.name + ' ' + s.group + ' ' + (s.status.built ? 'built' : 'unbuilt')}));
      const result = state.query.trim() ? await RX.search(state, items) : null;
      const allowed = result ? new Set(result.hits.map(h => h.id)) : null;
      for (const s of DATA.services) {
        if (allowed && !allowed.has(s.id)) continue;
        grid.append(el('article', {class: 'card'}, el('h3', {}, link('#/service/' + s.id, s.name)), el('p', {text: s.group}), serviceChips(s)));
      }
    };
    search.onChange(paint);
    box.append(h1, lead, search.element, grid);
    paint(search.state());
  }

  function serviceView(box, route) {
    const s = services.get(route.id);
    if (!s) { box.append(el('p', {text: t('docs.notFound')})); return; }
    const article = el('article', {class: 'article'});
    const tpl = document.getElementById('svc-' + s.id);
    article.append(el('p', {class: 'crumbs'}, link('#/services', t('nav.services'))), el('h1', {text: s.name}), serviceChips(s));
    if (tpl) article.append(tpl.content.cloneNode(true));
    if (s.doc) article.append(el('p', {}, link('#/docs/' + s.doc, t('svc.record'))));
    box.append(article);
  }

  function simulatorView(box) {
    const h1 = el('h1'); setText(h1, 'tools.title');
    const lead = el('p', {class: 'muted'}); setText(lead, 'tools.lead');
    const section = el('section', {class: 'card', 'aria-labelledby': 'sim-title'});
    const title = el('h2', {id: 'sim-title', style: 'margin:0'}); setText(title, 'sim.title');
    const demo = el('p', {class: 'demo-tag'}); setText(demo, 'sim.demo');
    const sample = JSON.stringify({Version: '2012-10-17', Statement: [
      {Sid: 'ReadInbox', Effect: 'Allow', Action: ['s3:GetObject', 's3:ListBucket'], Resource: ['arn:aws:s3:::inbox', 'arn:aws:s3:::inbox/*']},
      {Sid: 'NoSecrets', Effect: 'Deny', Action: 's3:*', Resource: 'arn:aws:s3:::inbox/secret/*'}]}, null, 2);
    const policy = el('textarea', {id: 'sim-policy', rows: '14', spellcheck: 'false'}); policy.value = store.get('sim-policy', sample);
    const action = el('input', {id: 'sim-action', type: 'text', value: 's3:GetObject'});
    const resource = el('input', {id: 'sim-resource', type: 'text', value: 'arn:aws:s3:::inbox/report.csv'});
    const run = el('button', {type: 'button', class: 'primary'}); const load = el('button', {type: 'button'});
    const out = el('div', {class: 'rx-out', role: 'status', 'aria-live': 'polite'});
    const field = (labelKey, input) => { const l = el('label', {for: input.id}); setText(l, labelKey); return el('div', {class: 'field'}, l, input); };
    const wildcard = pattern => new RegExp('^' + pattern.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.') + '$', 'i');
    const list = v => (Array.isArray(v) ? v : v == null ? [] : [v]);
    function evaluate() {
      store.set('sim-policy', policy.value);
      let doc;
      try { doc = JSON.parse(policy.value); } catch (e) { out.textContent = t('sim.badjson', e.message); return; }
      const statements = list(doc && doc.Statement);
      if (!statements.length) { out.textContent = t('sim.nostatement'); return; }
      const rows = [];
      let decision = null;
      statements.forEach((st, i) => {
        const name = st.Sid || ('#' + (i + 1));
        const actionHit = list(st.Action).some(a => wildcard(String(a)).test(action.value));
        const resourceHit = list(st.Resource).some(r => wildcard(String(r)).test(resource.value));
        const hit = actionHit && resourceHit;
        rows.push((hit ? '* ' : '  ') + name + ': ' + st.Effect + (actionHit ? ' action:match' : ' action:no') + (resourceHit ? ' resource:match' : ' resource:no'));
        if (hit && st.Effect === 'Deny') decision = decision && decision.effect === 'Deny' ? decision : {effect: 'Deny', name};
        if (hit && st.Effect === 'Allow' && !decision) decision = {effect: 'Allow', name};
      });
      const verdict = !decision ? t('sim.deniedImplicit') : decision.effect === 'Deny' ? t('sim.deniedExplicit') : t('sim.allowed');
      out.textContent = verdict + (decision ? '\n' + t('sim.matched', decision.name) : '') + '\n\n' + rows.join('\n');
      announce(verdict);
    }
    run.textContent = t('sim.run'); load.textContent = t('sim.sample');
    run.addEventListener('click', evaluate);
    load.addEventListener('click', () => { policy.value = sample; evaluate(); });
    section.append(title, demo, field('sim.policy', policy), el('div', {class: 'field row'}, field('sim.action', action), field('sim.resource', resource)), el('div', {class: 'actions', style: 'display:flex;gap:10px;flex-wrap:wrap'}, run, load), out);
    box.append(h1, lead, section);
    evaluate();
  }

  function docsIndexView(box) {
    const h1 = el('h1'); setText(h1, 'docs.title');
    const lead = el('p', {class: 'muted'}); setText(lead, 'docs.lead');
    box.append(h1, lead);
    for (const category of DATA.categories) {
      const inCat = DATA.docs.filter(d => d.category === category.id);
      if (!inCat.length) continue;
      box.append(el('h2', {text: category.label}), el('ul', {class: 'list'}, inCat.map(d => el('li', {}, el('a', {href: '#/docs/' + d.id}, d.title, el('small', {text: d.file}))))));
    }
  }

  function articleView(box, route) {
    const doc = docs.get(route.id);
    const tpl = doc && document.getElementById('doc-' + doc.id);
    if (!doc || !tpl) { box.append(el('p', {text: t('docs.notFound')})); return; }
    const article = el('article', {class: 'article'});
    const body = el('div', {class: 'body'});
    body.append(tpl.content.cloneNode(true));
    for (const pre of body.querySelectorAll('pre.code')) {
      const button = el('button', {type: 'button', class: 'copy-btn', text: t('docs.copy')});
      button.addEventListener('click', async () => { const ok = await copyText(pre.textContent.replace(new RegExp(t('docs.copy') + '$'), '')); button.textContent = ok ? t('docs.copied') : t('docs.copy'); setTimeout(() => { button.textContent = t('docs.copy'); }, 1500); });
      pre.prepend(button);
      button.setAttribute('aria-label', t('docs.copy'));
    }
    // find in this article, with its own adjacent builder and its own state
    const find = RX.create({scope: 'article', label: t('docs.find'), placeholder: t('docs.find'), flags: settings.flags, t});
    const count = el('p', {class: 'muted', role: 'status', 'aria-live': 'polite'});
    const original = body.innerHTML;
    const highlight = async state => {
      body.innerHTML = original;
      count.textContent = '';
      if (!state.query.trim()) return;
      const probe = await RX.search(state, [{id: 'x', text: body.textContent}]);
      if (probe.error || probe.slow) { count.textContent = probe.slow ? t('rx.slow') : ''; return; }
      let pattern;
      try { pattern = state.mode === 'regex' ? new RegExp(state.query, state.flags.replace(/[gy]/g, '') + 'g') : new RegExp(state.query.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi'); } catch (e) { return; }
      let total = 0;
      const walker = document.createTreeWalker(body, NodeFilter.SHOW_TEXT, {acceptNode: n => (n.parentElement && /^(SCRIPT|STYLE|BUTTON)$/.test(n.parentElement.tagName) ? NodeFilter.FILTER_REJECT : NodeFilter.FILTER_ACCEPT)});
      const nodes = []; while (walker.nextNode()) nodes.push(walker.currentNode);
      for (const node of nodes) {
        const text = node.nodeValue; pattern.lastIndex = 0;
        const matches = []; let m;
        while ((m = pattern.exec(text)) !== null && total + matches.length < RX.LIMITS.maxMatches) { if (m[0] === '') { pattern.lastIndex++; continue; } matches.push({index: m.index, length: m[0].length}); }
        if (!matches.length) continue;
        const frag = document.createDocumentFragment(); let at = 0;
        for (const hit of matches) { frag.append(text.slice(at, hit.index)); frag.append(el('mark', {text: text.substr(hit.index, hit.length)})); at = hit.index + hit.length; }
        frag.append(text.slice(at)); node.replaceWith(frag); total += matches.length;
      }
      count.textContent = t('docs.matches', total);
      const first = body.querySelector('mark'); if (first) first.classList.add('current');
    };
    find.onChange(highlight);
    const sameCategory = DATA.docs.filter(d => d.category === doc.category && d.id !== doc.id).slice(0, 8);
    const related = sameCategory.length ? el('section', {}, el('h2', {text: t('docs.related')}), el('ul', {class: 'list'}, sameCategory.map(d => el('li', {}, el('a', {href: '#/docs/' + d.id}, d.title))))) : null;
    const source = el('p', {class: 'muted'}, t('docs.source') + ': ', el('code', {text: doc.file}), ' · ' + t('docs.englishOnly'));
    article.append(el('p', {class: 'crumbs'}, link('#/docs', t('nav.docs')), ' / ' + categoryLabel(doc.category)), el('div', {class: 'tools'}, find.element, count), body, related, source);
    box.append(article);
    if (route.anchor) setTimeout(() => { const target = document.getElementById(route.anchor) || box.querySelector('[id="' + route.anchor + '"]'); if (target) target.scrollIntoView(); }, 0);
  }

  function searchView(box) {
    const h1 = el('h1'); setText(h1, 'search.label');
    const hint = el('p', {class: 'muted'}); setText(hint, 'search.hint');
    const list = el('ul', {class: 'list', 'aria-live': 'polite'});
    const info = el('p', {role: 'status'});
    box.append(h1, hint, info, list);
    const state = globalSearch.state();
    RX.search(state, docItems()).then(result => {
      list.textContent = '';
      if (result.idle) { info.textContent = ''; return; }
      if (result.error) { info.textContent = t('search.invalid', result.error); return; }
      if (result.slow) { info.textContent = t('rx.slow'); return; }
      info.textContent = result.hits.length ? t('search.results', result.hits.length) : t('search.none');
      for (const hit of result.hits.slice(0, 60)) { const d = docs.get(hit.id); list.append(el('li', {}, el('a', {href: '#/docs/' + d.id}, d.title + ' · ' + categoryLabel(d.category), el('small', {text: hit.snippet})))); }
      announce(info.textContent);
    });
  }

  function settingsView(box) {
    const h1 = el('h1'); setText(h1, 'settings.title');
    const lead = el('p', {class: 'muted'}); setText(lead, 'settings.lead');
    const finder = RX.create({scope: 'settings', label: t('settings.search'), placeholder: t('settings.search'), flags: settings.flags, t});
    const listBox = el('div', {class: 'card'});
    const none = el('p', {class: 'muted', role: 'status'});
    const seg = (name, options, onPick) => el('div', {class: 'seg', role: 'group'}, options.map(([value, labelKey]) => {
      const b = el('button', {type: 'button', 'aria-pressed': String(settings[name] === value), text: t(labelKey)});
      b.addEventListener('click', () => { onPick(value); });
      return b;
    }));
    const rows = [
      {id: 'language', key: 'settings.language', control: () => seg('lang', [['en', 'opt.en'], ['yue', 'opt.yue'], ['both', 'opt.both']], v => { settings.lang = v; saveSettings(); rerenderAll(); })},
      {id: 'theme', key: 'settings.theme', control: () => seg('theme', [['system', 'opt.system'], ['light', 'opt.light'], ['dark', 'opt.dark']], v => { settings.theme = v; saveSettings(); applyAppearance(); rerenderAll(); })},
      {id: 'motion', key: 'settings.motion', control: () => seg('motion', [['full', 'opt.full'], ['reduced', 'opt.reduced']], v => { settings.motion = v; saveSettings(); applyAppearance(); rerenderAll(); })},
      {id: 'size', key: 'settings.size', control: () => seg('size', [['small', 'opt.small'], ['medium', 'opt.medium'], ['large', 'opt.large']], v => { settings.size = v; saveSettings(); applyAppearance(); rerenderAll(); })},
      {id: 'workspace', key: 'settings.workspace', control: () => seg('workspace', [['on', 'opt.on'], ['off', 'opt.off']], v => { settings.workspace = v; saveSettings(); rerenderAll(true); })},
      {id: 'regex', key: 'settings.regex', control: () => el('div', {class: 'seg', role: 'group'}, ['i', 'm', 's', 'u'].map(f => { const b = el('button', {type: 'button', 'aria-pressed': String(settings.flags.includes(f)), text: f, title: t('rx.flag.' + f)}); b.addEventListener('click', () => { settings.flags = settings.flags.includes(f) ? settings.flags.replace(f, '') : settings.flags + f; saveSettings(); b.setAttribute('aria-pressed', String(settings.flags.includes(f))); }); return b; }))},
      {id: 'progress', key: 'settings.progress', control: () => { const b = el('button', {type: 'button', text: t('settings.clear')}); b.addEventListener('click', () => { store.remove('progress'); announce(t('settings.clear')); }); return b; }},
      {id: 'layout', key: 'settings.layout', control: () => { const b = el('button', {type: 'button', text: t('settings.clear')}); b.addEventListener('click', () => { store.remove('layout'); announce(t('settings.clear')); rerenderAll(true); }); return b; }},
      {id: 'reset', key: 'settings.reset', control: () => { const b = el('button', {type: 'button', text: t('settings.reset')}); b.addEventListener('click', () => { settings = Object.assign({}, DEFAULTS); saveSettings(); store.remove('progress'); store.remove('layout'); store.remove('sim-policy'); applyAppearance(); rerenderAll(true); }); return b; }},
    ];
    const paint = async state => {
      listBox.textContent = '';
      const items = rows.map(r => ({id: r.id, text: t(r.key) + ' ' + t(r.key + '.help')}));
      const result = state.query.trim() ? await RX.search(state, items) : null;
      const allowed = result ? new Set(result.hits.map(h => h.id)) : null;
      let shown = 0;
      for (const r of rows) {
        if (allowed && !allowed.has(r.id)) continue;
        shown++;
        const id = 'set-' + r.id;
        const label = el('strong', {id, text: t(r.key)});
        const help = el('p', {class: 'help', text: t(r.key + '.help')});
        const control = r.control(); control.setAttribute('aria-labelledby', id);
        listBox.append(el('div', {class: 'setting'}, label, help, control));
      }
      none.textContent = shown ? '' : t('settings.none');
    };
    finder.onChange(paint);
    box.append(h1, lead, finder.element, listBox, none);
    paint(finder.state());
  }

  const VIEWS = {
    home: homeView, walkthroughs: walkthroughsView, walkthrough: walkthroughView, services: servicesView, service: serviceView,
    tools: simulatorView, docs: (box, route) => (route.id ? articleView(box, route) : docsIndexView(box)), search: searchView, settings: settingsView,
  };
  function mountView(box, route) {
    box.textContent = '';
    const view = VIEWS[route.kind];
    if (!view) { box.append(el('p', {text: t('docs.notFound')})); return; }
    view(box, route);
  }

  // ---- header ----------------------------------------------------------------------------------
  const NAV = [['home', '#/', 'nav.home'], ['walkthroughs', '#/walkthroughs', 'nav.walkthroughs'], ['services', '#/services', 'nav.services'], ['tools', '#/tools', 'nav.tools'], ['docs', '#/docs', 'nav.docs'], ['settings', '#/settings', 'nav.settings']];
  const globalSearch = RX.create({scope: 'global', label: t('search.label'), placeholder: t('search.placeholder'), flags: settings.flags, t});
  globalSearch.onChange(() => {
    if (parseRoute().kind === 'search') render(); else if (globalSearch.state().query.trim()) location.hash = '#/search';
  });
  function paintHeader() {
    const route = parseRoute();
    const nav = $('#primary-nav'); nav.textContent = '';
    for (const [kind, href, key] of NAV) {
      const a = el('a', {href, text: t(key)});
      const current = route.kind === kind || (kind === 'walkthroughs' && route.kind === 'walkthrough') || (kind === 'services' && route.kind === 'service');
      if (current) a.setAttribute('aria-current', 'page');
      nav.append(a);
    }
    const quick = $('#quick'); quick.textContent = '';
    const select = el('select', {'aria-label': t('settings.language')});
    for (const [value, key] of [['en', 'opt.en'], ['yue', 'opt.yue'], ['both', 'opt.both']]) select.append(el('option', {value, text: t(key), selected: settings.lang === value}));
    select.addEventListener('change', () => { settings.lang = select.value; saveSettings(); rerenderAll(); });
    const theme = el('button', {type: 'button', 'aria-label': t('settings.theme') + ': ' + t('opt.' + settings.theme), text: t('opt.' + settings.theme)});
    theme.addEventListener('click', () => { const order = ['system', 'light', 'dark']; settings.theme = order[(order.indexOf(settings.theme) + 1) % 3]; saveSettings(); applyAppearance(); paintHeader(); });
    quick.append(select, theme);
    for (const node of document.querySelectorAll('[data-i18n]')) setText(node, node.dataset.i18n);
    globalSearch.relabel({label: t('search.label'), placeholder: t('search.placeholder')});
    $('#top').dataset.ready = '1';
  }

  // ---- workspace (tabs, splits, saved layouts) --------------------------------------------------
  const wide = window.matchMedia('(min-width: 1100px)');
  let dock = null, applyingHash = false;
  const useWorkspace = () => settings.workspace === 'on' && wide.matches && Boolean(window['dockview-core']);

  function buildWorkspace(main, route) {
    main.classList.add('workspace-on');
    const nav = el('nav', {class: 'ws-nav', 'aria-label': t('ws.contents')});
    nav.append(el('p', {class: 'muted', text: t('ws.hint')}));
    const addLinks = (heading, items) => { nav.append(el('h2', {text: heading})); for (const [href, text] of items) { const a = el('a', {href, text}); a.dataset.route = href; nav.append(a); } };
    addLinks(t('nav.home'), [['#/', t('nav.home')], ['#/walkthroughs', t('nav.walkthroughs')], ['#/services', t('nav.services')], ['#/tools', t('nav.tools')], ['#/settings', t('nav.settings')]]);
    for (const category of DATA.categories) addLinks(category.label, DATA.docs.filter(d => d.category === category.id).map(d => ['#/docs/' + d.id, d.title]));
    const host = el('div', {id: 'dock', class: 'dv-theme-site'});
    main.append(el('div', {class: 'ws'}, nav, host));
    const lib = window['dockview-core'];
    class View {
      constructor() { this.element = el('div', {class: 'panel-body'}); }
      init(params) { mountView(this.element, parseRouteFrom(params.params.route)); }
      dispose() {}
    }
    class Tab {
      constructor() { this.element = el('div', {class: 'ws-tab'}); this.label = el('span'); this.button = el('button', {class: 'ws-close', type: 'button', text: '×'}); this.element.append(this.label, this.button); }
      init(params) {
        const show = title => { this.label.textContent = title || ''; const text = t('ws.closeTab', title || ''); this.button.setAttribute('aria-label', text); this.button.title = text; };
        show(params.title);
        params.api.onDidTitleChange(e => show(e.title));
        this.button.addEventListener('pointerdown', e => e.stopPropagation());
        this.button.addEventListener('click', e => { e.stopPropagation(); params.api.close(); });
      }
    }
    dock = lib.createDockview(host, {theme: {name: 'site', className: 'dv-theme-site', gap: 4}, dndStrategy: 'pointer', createComponent: () => new View(), defaultTabComponent: 'tab', createTabComponent: () => new Tab()});
    const saved = store.get('layout', null);
    if (saved) { try { dock.fromJSON(saved); } catch (e) { store.remove('layout'); dock.clear(); } }
    dock.onDidLayoutChange(() => store.set('layout', dock.toJSON()));
    dock.onDidActivePanelChange(panel => {
      if (!panel || applyingHash) return;
      const target = panel.params && panel.params.route;
      if (target && '#/' + target !== location.hash && !(target === 'home' && (location.hash === '' || location.hash === '#/'))) { applyingHash = true; location.hash = target === 'home' ? '#/' : '#/' + target; setTimeout(() => { applyingHash = false; }, 0); }
      markCurrent();
    });
    openPanel(route);
  }
  const parseRouteFrom = key => { const [kind, id] = String(key).split('/'); return {kind: kind || 'home', id: id || '', anchor: '', key, query: ''}; };
  function openPanel(route) {
    if (!dock) return;
    const key = route.key;
    const existing = dock.getPanel(key);
    applyingHash = true;
    if (existing) existing.api.setActive();
    else dock.addPanel({id: key, component: 'view', title: routeTitle(route), params: {route: key}});
    setTimeout(() => { applyingHash = false; }, 0);
    markCurrent();
  }
  function markCurrent() {
    const route = parseRoute();
    for (const a of document.querySelectorAll('.ws-nav a')) {
      if (a.getAttribute('href') === (route.key === 'home' ? '#/' : '#/' + route.key)) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current');
    }
  }

  // ---- rendering the page ----------------------------------------------------------------------
  function render() {
    const main = $('#main');
    const route = parseRoute();
    paintHeader();
    document.title = routeTitle(route) + ' · ' + strings('en').brand;
    if (useWorkspace() && route.kind !== 'search') {
      if (!dock) { main.textContent = ''; buildWorkspace(main, route); } else openPanel(route);
    } else {
      disposeWorkspace(main);
      mountView(main, route);
      window.scrollTo(0, 0);
    }
    announce(routeTitle(route));
  }
  function disposeWorkspace(main) {
    if (dock) { try { dock.dispose(); } catch (e) { /* already gone */ } dock = null; }
    main.classList.remove('workspace-on');
  }
  function rerenderAll(forceRebuild) {
    const main = $('#main');
    if (forceRebuild || dock) { disposeWorkspace(main); }
    globalSearch.relabel({label: t('search.label'), placeholder: t('search.placeholder')});
    render();
  }

  window.addEventListener('hashchange', () => { if (!applyingHash) render(); else paintHeader(); });
  wide.addEventListener('change', () => rerenderAll(true));
  $('#global-search').append(globalSearch.element);
  applyAppearance();
  render();
})();
