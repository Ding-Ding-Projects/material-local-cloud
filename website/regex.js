// Search boxes and their adjacent regex builders.
// Every search owns its own state ({mode, query, flags}); the builder edits that same state, so the
// search field, the pattern field, the flags, the validation message and the mode never disagree.
// A regular expression never runs on the page itself: it runs in a worker that is stopped after a short
// time, and every input is cut to a fixed size first.
(function () {
  'use strict';
  const LIMITS = {timeoutMs: 800, maxMatches: 200, maxText: 20000, maxSnippet: 140, maxReplace: 4000};

  function workerBody() {
    self.onmessage = function (event) {
      const job = event.data;
      try {
        if (job.kind === 'search') {
          const re = new RegExp(job.pattern, job.flags.replace(/[gy]/g, ''));
          const hits = [];
          for (const item of job.items) {
            const m = re.exec(item.text);
            if (m) hits.push({id: item.id, index: m.index, text: m[0].slice(0, 80)});
          }
          self.postMessage({ok: true, hits});
        } else {
          const flags = job.flags.includes('g') ? job.flags : job.flags + 'g';
          const re = new RegExp(job.pattern, flags);
          const matches = [];
          let m, count = 0;
          while ((m = re.exec(job.text)) !== null) {
            matches.push({index: m.index, text: m[0], groups: Array.prototype.slice.call(m, 1)});
            if (m[0] === '') re.lastIndex++;
            if (++count >= job.max) break;
          }
          let replaced = null;
          if (job.replacement !== null) replaced = job.text.replace(new RegExp(job.pattern, flags), job.replacement).slice(0, job.maxReplace);
          self.postMessage({ok: true, matches, truncated: count >= job.max, replaced});
        }
      } catch (error) {
        self.postMessage({ok: false, error: String(error && error.message || error)});
      }
    };
  }
  const workerUrl = (function () {
    try { return URL.createObjectURL(new Blob(['(' + workerBody.toString() + ')()'], {type: 'text/javascript'})); } catch (e) { return null; }
  })();

  function compileError(pattern, flags) {
    if (pattern === '') return null;
    try { new RegExp(pattern, flags.replace(/[gy]/g, '')); return null; } catch (e) { return String(e.message || e).replace(/^Invalid regular expression: /, ''); }
  }

  function run(job) {
    return new Promise(resolve => {
      if (!workerUrl) {
        // Without workers the page refuses to run a pattern rather than risk freezing.
        resolve({ok: false, error: 'This browser cannot run patterns safely.', unavailable: true});
        return;
      }
      let worker;
      try { worker = new Worker(workerUrl); } catch (e) { resolve({ok: false, error: 'This browser cannot run patterns safely.', unavailable: true}); return; }
      const timer = setTimeout(() => { worker.terminate(); resolve({ok: false, slow: true}); }, LIMITS.timeoutMs);
      worker.onmessage = event => { clearTimeout(timer); worker.terminate(); resolve(event.data); };
      worker.onerror = () => { clearTimeout(timer); worker.terminate(); resolve({ok: false, error: 'The pattern could not run.'}); };
      worker.postMessage(job);
    });
  }

  const snippetOf = (text, index, length) => {
    const start = Math.max(0, index - 50);
    return (start > 0 ? '… ' : '') + text.slice(start, index + Math.max(length, 1) + 90).replace(/\s+/g, ' ') + ' …';
  };

  // items: [{id, text}]. Returns {hits:[{id, snippet}], error, slow}.
  async function search(state, items) {
    const query = state.query;
    if (!query.trim()) return {hits: [], idle: true};
    if (state.mode === 'regex') {
      const error = compileError(query, state.flags);
      if (error) return {hits: [], error};
      const trimmed = items.map(item => ({id: item.id, text: item.text.slice(0, LIMITS.maxText)}));
      const result = await run({kind: 'search', pattern: query, flags: state.flags, items: trimmed});
      if (result.slow) return {hits: [], slow: true};
      if (!result.ok) return {hits: [], error: result.error};
      const text = new Map(trimmed.map(item => [item.id, item.text]));
      return {hits: result.hits.map(hit => ({id: hit.id, snippet: snippetOf(text.get(hit.id), hit.index, hit.text.length)}))};
    }
    const needle = query.toLowerCase();
    const hits = [];
    for (const item of items) {
      const at = item.text.toLowerCase().indexOf(needle);
      if (at >= 0) hits.push({id: item.id, snippet: snippetOf(item.text, at, needle.length)});
    }
    return {hits};
  }

  const TOKENS = [['rx.tok.digit', '\\d'], ['rx.tok.word', '\\w+'], ['rx.tok.space', '\\s'], ['rx.tok.any', '.'], ['rx.tok.start', '^'], ['rx.tok.end', '$'], ['rx.tok.group', '(  )'], ['rx.tok.either', 'a|b'], ['rx.tok.many', '+'], ['rx.tok.maybe', '?']];
  const FLAGS = ['i', 'm', 's', 'u', 'g'];
  let counter = 0;

  function create(options) {
    const t = options.t;
    const id = 'sb' + (++counter);
    const state = {mode: options.mode || 'text', query: options.query || '', flags: options.flags || 'i', test: '', replacement: ''};
    const el = (tag, attrs, ...children) => {
      const node = document.createElement(tag);
      for (const [k, v] of Object.entries(attrs || {})) { if (k === 'class') node.className = v; else if (k === 'text') node.textContent = v; else node.setAttribute(k, v); }
      for (const child of children) node.append(child);
      return node;
    };
    const root = el('div', {class: 'search', 'data-scope': options.scope});
    const input = el('input', {type: 'search', id: id + '-q', autocomplete: 'off', spellcheck: 'false', 'aria-describedby': id + '-msg'});
    const label = el('label', {class: 'sr-only', for: id + '-q'});
    const textMode = el('button', {type: 'button', 'data-mode': 'text'});
    const regexMode = el('button', {type: 'button', 'data-mode': 'regex'});
    const mode = el('div', {class: 'mode', role: 'group'}, textMode, regexMode);
    const toggle = el('button', {type: 'button', class: 'rx-toggle', 'aria-expanded': 'false', 'aria-controls': id + '-panel'});
    const row = el('div', {class: 'search-row'}, label, input, mode, toggle);
    const message = el('div', {class: 'search-msg', id: id + '-msg', role: 'status', 'aria-live': 'polite'});
    // builder
    const pattern = el('input', {type: 'text', id: id + '-p', autocomplete: 'off', spellcheck: 'false'});
    const patternLabel = el('label', {for: id + '-p'});
    const flagsBox = el('div', {class: 'rx-flags', role: 'group'});
    const flagButtons = FLAGS.map(flag => { const b = el('button', {type: 'button', 'data-flag': flag}); b.textContent = flag; flagsBox.append(b); return b; });
    const flagsLabel = el('span', {class: 'rx-note'});
    const tokensBox = el('div', {class: 'rx-tokens', role: 'group'});
    const tokensLabel = el('span', {class: 'rx-note'});
    const testArea = el('textarea', {id: id + '-t', spellcheck: 'false'});
    const testLabel = el('label', {for: id + '-t'});
    const replacement = el('input', {type: 'text', id: id + '-r', autocomplete: 'off', spellcheck: 'false'});
    const replacementLabel = el('label', {for: id + '-r'});
    const matchesOut = el('div', {class: 'rx-out', role: 'status', 'aria-live': 'polite'});
    const replaceOut = el('div', {class: 'rx-out'});
    const replaceLabel = el('span', {class: 'rx-note'});
    const engineNote = el('div', {class: 'rx-note'});
    const panel = el('div', {class: 'rx-panel', id: id + '-panel', hidden: ''},
      el('div', {class: 'field'}, patternLabel, pattern),
      el('div', {class: 'field'}, flagsLabel, flagsBox),
      el('div', {class: 'field'}, tokensLabel, tokensBox),
      el('div', {class: 'field'}, testLabel, testArea),
      el('div', {class: 'field'}, replacementLabel, replacement),
      el('div', {class: 'field'}, el('span', {class: 'rx-note', 'data-k': 'matches'}), matchesOut),
      el('div', {class: 'field'}, replaceLabel, replaceOut),
      engineNote);
    root.append(row, message, panel);
    const matchesLabel = panel.querySelector('[data-k=matches]');
    for (const [key, text] of TOKENS) {
      const b = el('button', {type: 'button', 'data-token': text});
      b.dataset.key = key;
      tokensBox.append(b);
    }
    let lookbehind = true;
    try { new RegExp('(?<=a)b'); } catch (e) { lookbehind = false; }

    function paintText() {
      label.textContent = options.label;
      input.placeholder = options.placeholder;
      textMode.textContent = t('search.mode.text');
      regexMode.textContent = t('search.mode.regex');
      toggle.textContent = t('search.builder');
      mode.setAttribute('aria-label', options.label);
      patternLabel.textContent = t('rx.pattern');
      flagsLabel.textContent = t('rx.flags');
      tokensLabel.textContent = t('rx.insert');
      testLabel.textContent = t('rx.test');
      replacementLabel.textContent = t('rx.replace');
      matchesLabel.textContent = t('rx.matches');
      replaceLabel.textContent = t('rx.preview');
      for (const b of flagButtons) { b.title = t('rx.flag.' + b.dataset.flag); b.setAttribute('aria-label', t('rx.flag.' + b.dataset.flag) + ' (' + b.dataset.flag + ')'); }
      for (const b of tokensBox.children) { b.textContent = t(b.dataset.key) + '  ' + b.dataset.token; b.setAttribute('aria-label', t(b.dataset.key) + ' ' + b.dataset.token); }
      engineNote.textContent = t('rx.engine') + ' ' + t('rx.lookbehind', lookbehind ? t('rx.supported') : t('rx.unsupported'));
    }

    let notify = null;
    function paintState() {
      if (input.value !== state.query) input.value = state.query;
      if (pattern.value !== state.query) pattern.value = state.query;
      textMode.setAttribute('aria-pressed', String(state.mode === 'text'));
      regexMode.setAttribute('aria-pressed', String(state.mode === 'regex'));
      for (const b of flagButtons) b.setAttribute('aria-pressed', String(state.flags.includes(b.dataset.flag)));
      const error = state.mode === 'regex' ? compileError(state.query, state.flags) : null;
      message.textContent = error ? t('search.invalid', error) : (state.mode === 'regex' && state.query ? t('rx.valid') : '');
      message.classList.toggle('bad', Boolean(error));
      input.setAttribute('aria-invalid', String(Boolean(error)));
    }

    let timer = 0;
    async function runBuilder() {
      const text = state.test.slice(0, LIMITS.maxText);
      const parts = [];
      if (state.test.length > LIMITS.maxText) parts.push(t('rx.toolong', LIMITS.maxText));
      if (!state.query) { matchesOut.textContent = parts.join('\n'); replaceOut.textContent = ''; return; }
      const error = compileError(state.query, state.flags);
      if (error) { matchesOut.textContent = t('search.invalid', error); replaceOut.textContent = ''; return; }
      const result = await run({kind: 'test', pattern: state.query, flags: state.flags, text, replacement: state.replacement === '' ? null : state.replacement, max: LIMITS.maxMatches, maxReplace: LIMITS.maxReplace});
      if (result.slow) { matchesOut.textContent = t('rx.slow'); replaceOut.textContent = ''; return; }
      if (!result.ok) { matchesOut.textContent = result.error; replaceOut.textContent = ''; return; }
      if (!result.matches.length) parts.push(t('rx.nomatch'));
      result.matches.slice(0, 50).forEach((m, i) => parts.push((i + 1) + '. [' + m.index + '] ' + JSON.stringify(m.text) + (m.groups.length ? '  groups: ' + JSON.stringify(m.groups) : '')));
      if (result.truncated) parts.push(t('rx.truncated', LIMITS.maxMatches));
      matchesOut.textContent = parts.join('\n');
      replaceOut.textContent = result.replaced === null ? '' : result.replaced;
    }

    function changed(source) {
      paintState();
      clearTimeout(timer);
      timer = setTimeout(runBuilder, 150);
      if (notify) notify(Object.assign({}, state), source);
    }
    input.addEventListener('input', () => { state.query = input.value; changed('input'); });
    input.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); changed('enter'); } });
    pattern.addEventListener('input', () => { state.query = pattern.value; if (state.mode !== 'regex') state.mode = 'regex'; changed('pattern'); });
    for (const b of [textMode, regexMode]) b.addEventListener('click', () => { state.mode = b.dataset.mode; changed('mode'); });
    for (const b of flagButtons) b.addEventListener('click', () => {
      const flag = b.dataset.flag;
      state.flags = state.flags.includes(flag) ? state.flags.replace(flag, '') : state.flags + flag;
      changed('flags');
    });
    for (const b of tokensBox.children) b.addEventListener('click', () => {
      state.mode = 'regex';
      const at = pattern.selectionStart == null ? state.query.length : pattern.selectionStart;
      state.query = state.query.slice(0, at) + b.dataset.token + state.query.slice(at);
      changed('token');
      pattern.focus();
    });
    testArea.addEventListener('input', () => { state.test = testArea.value; changed('test'); });
    replacement.addEventListener('input', () => { state.replacement = replacement.value; changed('replacement'); });
    toggle.addEventListener('click', () => {
      const open = panel.hidden;
      panel.hidden = !open;
      toggle.setAttribute('aria-expanded', String(open));
      if (open) { if (state.mode !== 'regex') { state.mode = 'regex'; changed('mode'); } pattern.focus(); }
    });

    paintText();
    paintState();
    return {
      element: root,
      state: () => Object.assign({}, state),
      onChange(callback) { notify = callback; },
      setState(next) { Object.assign(state, next); paintState(); },
      setQuery(query, nextMode) { state.query = query; if (nextMode) state.mode = nextMode; changed('set'); },
      relabel(newOptions) { Object.assign(options, newOptions); paintText(); paintState(); },
      focus() { input.focus(); },
      openBuilder() { if (panel.hidden) toggle.click(); },
    };
  }

  window.RX = {create, search, run, compileError, LIMITS};
})();
