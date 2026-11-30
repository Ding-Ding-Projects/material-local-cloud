'use strict';
const log = document.getElementById('log');
const status = document.getElementById('status');
const cancel = document.getElementById('cancel');
const actionButtons = [...document.querySelectorAll('[data-action]')];
const themeButton = document.getElementById('theme');
const themes = ['system', 'light', 'dark'];
let busy = false;

function applyTheme(name) {
  if (name === 'system') document.documentElement.removeAttribute('data-theme');
  else document.documentElement.setAttribute('data-theme', name);
  themeButton.textContent = 'Theme: ' + name;
  themeButton.setAttribute('aria-pressed', String(name !== 'system'));
  try { localStorage.setItem('theme', name); } catch { /* storage is optional */ }
}
let stored = 'system';
try { stored = localStorage.getItem('theme') || 'system'; } catch { /* storage is optional */ }
applyTheme(themes.includes(stored) ? stored : 'system');
themeButton.addEventListener('click', () => {
  applyTheme(themes[(themes.indexOf(document.documentElement.getAttribute('data-theme') || 'system') + 1) % themes.length]);
});

function setBusy(value) {
  busy = value;
  for (const button of actionButtons) button.disabled = value;
  cancel.disabled = !value;
}

function append(text) {
  const nearBottom = log.scrollHeight - log.scrollTop - log.clientHeight < 40;
  log.textContent += text;
  if (log.textContent.length > 400000) log.textContent = log.textContent.slice(-300000);
  if (nearBottom) log.scrollTop = log.scrollHeight;
}

window.buildTool.info().then(info => {
  if (!info.ok) {
    document.getElementById('commit').textContent = 'unavailable';
    status.textContent = info.error;
    setBusy(true);
    cancel.disabled = true;
    return;
  }
  document.getElementById('commit').textContent = info.commit;
  document.getElementById('files').textContent = String(info.files);
  document.getElementById('folder').textContent = info.folder;
});

for (const button of actionButtons) {
  button.addEventListener('click', async () => {
    if (busy) return;
    log.textContent = '';
    setBusy(true);
    status.textContent = 'Unpacking and starting. The first run copies the source and checks every file.';
    const result = await window.buildTool.run(button.dataset.action);
    if (!result.ok) { status.textContent = result.error; setBusy(false); }
  });
}
cancel.addEventListener('click', () => { window.buildTool.cancel(); status.textContent = 'Cancelling.'; });
document.getElementById('output').addEventListener('click', async () => {
  const result = await window.buildTool.openOutput();
  if (!result.ok) status.textContent = result.error;
});
window.buildTool.onLog(append);
window.buildTool.onDone(result => {
  setBusy(false);
  status.textContent = result.code === 0 ? 'Finished: exit code 0.' : 'Stopped: exit code ' + result.code + '. The log above has the reason.';
});
