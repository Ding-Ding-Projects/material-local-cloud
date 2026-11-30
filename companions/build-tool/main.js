'use strict';
// Portable build tool for Material Local Cloud. It carries the complete source of its commit,
// unpacks it with every file hash checked, and runs the repository's own build.bat and build-installer.bat.
const {app, BrowserWindow, ipcMain, shell, session} = require('electron');
const {spawn} = require('node:child_process');
const crypto = require('node:crypto');
const fs = require('node:fs');
const path = require('node:path');
const zlib = require('node:zlib');

const ACTIONS = {
  build: {script: 'build.bat', args: []},
  run: {script: 'build.bat', args: ['--run']},
  installer: {script: 'build-installer.bat', args: []},
};

function bundlePath() {
  const packaged = path.join(process.resourcesPath || '', 'source.bin');
  if (fs.existsSync(packaged)) return packaged;
  return path.join(__dirname, '..', '..', 'out', 'companions', 'source.bin');
}

function readBundle() {
  const file = bundlePath();
  if (!fs.existsSync(file)) throw new Error('This build of the tool carries no source bundle.');
  const data = zlib.gunzipSync(fs.readFileSync(file));
  const length = data.readUInt32BE(0);
  const manifest = JSON.parse(data.subarray(4, 4 + length).toString('utf8'));
  return {manifest, data, offset: 4 + length};
}

function workspaceFor(commit) {
  return path.join(app.getPath('userData'), 'workspace', commit);
}

function prepareSource() {
  const {manifest, data, offset} = readBundle();
  const target = workspaceFor(manifest.source);
  const marker = path.join(target, '.prepared.json');
  if (fs.existsSync(marker)) {
    const previous = JSON.parse(fs.readFileSync(marker, 'utf8'));
    if (previous.source === manifest.source && previous.files === manifest.files.length) {
      return {commit: manifest.source, files: manifest.files.length, folder: target, reused: true};
    }
  }
  fs.mkdirSync(target, {recursive: true});
  const root = path.resolve(target) + path.sep;
  let cursor = offset;
  for (const entry of manifest.files) {
    const bytes = data.subarray(cursor, cursor + entry.size);
    cursor += entry.size;
    if (crypto.createHash('sha256').update(bytes).digest('hex') !== entry.sha256) throw new Error('Source file failed its hash check: ' + entry.path);
    const destination = path.resolve(target, ...entry.path.split('/'));
    if (!destination.startsWith(root) || path.isAbsolute(entry.path) || entry.path.split('/').includes('..')) throw new Error('Unsafe path in the source bundle: ' + entry.path);
    fs.mkdirSync(path.dirname(destination), {recursive: true});
    fs.writeFileSync(destination, bytes);
  }
  // The unpacked copy has no history; this manifest names the commit it came from.
  fs.writeFileSync(path.join(target, 'EMBEDDED-SOURCE.json'), JSON.stringify({source: manifest.source, files: manifest.files.map(f => ({path: f.path, sha256: f.sha256}))}));
  fs.writeFileSync(marker, JSON.stringify({source: manifest.source, files: manifest.files.length}));
  return {commit: manifest.source, files: manifest.files.length, folder: target, reused: false};
}

// Command-line probes used by the release build and by checks. Neither opens a window.
const probe = process.argv.indexOf('--embedded-source-commit');
if (probe !== -1 && process.argv[probe + 1]) {
  try {
    fs.writeFileSync(process.argv[probe + 1], readBundle().manifest.source);
    app.exit(0);
  } catch (error) {
    console.error(error.message);
    app.exit(1);
  }
} else if (process.argv.includes('--self-test')) {
  app.whenReady().then(() => {
    try {
      const result = prepareSource();
      const needed = ['build.bat', 'build-installer.bat', 'src/LocalCloud.Core/LocalCloud.Core.csproj'];
      for (const name of needed) if (!fs.existsSync(path.join(result.folder, ...name.split('/')))) throw new Error('Missing after unpack: ' + name);
      console.log('Self test passed: ' + result.files + ' files of ' + result.commit);
      app.exit(0);
    } catch (error) {
      console.error('Self test failed: ' + error.message);
      app.exit(1);
    }
  });
} else {
  let child = null;
  let win = null;
  const send = (channel, payload) => { if (win && !win.isDestroyed()) win.webContents.send(channel, payload); };

  const createWindow = () => {
    win = new BrowserWindow({
      width: 980, height: 720, minWidth: 360, minHeight: 480,
      title: 'Material Local Cloud build tool',
      webPreferences: {preload: path.join(__dirname, 'preload.js'), contextIsolation: true, nodeIntegration: false, sandbox: true},
    });
    win.removeMenu();
    win.webContents.setWindowOpenHandler(() => ({action: 'deny'}));
    win.webContents.on('will-navigate', event => event.preventDefault());
    win.loadFile(path.join(__dirname, 'renderer', 'index.html'));
  };

  ipcMain.handle('info', () => {
    try {
      const {manifest} = readBundle();
      return {ok: true, commit: manifest.source, files: manifest.files.length, folder: workspaceFor(manifest.source)};
    } catch (error) { return {ok: false, error: error.message}; }
  });
  ipcMain.handle('prepare', () => {
    try { return {ok: true, ...prepareSource()}; } catch (error) { return {ok: false, error: error.message}; }
  });
  ipcMain.handle('run', (_event, kind) => {
    const action = ACTIONS[kind];
    if (!action) return {ok: false, error: 'Unknown action.'};
    if (child) return {ok: false, error: 'A build is already running.'};
    let prepared;
    try { prepared = prepareSource(); } catch (error) { return {ok: false, error: error.message}; }
    const line = ['"' + path.join(prepared.folder, action.script) + '"', ...action.args].join(' ');
    send('log', 'Running ' + action.script + ' ' + action.args.join(' ') + '\n');
    child = spawn('cmd.exe', ['/d', '/s', '/c', '"' + line + '"'], {cwd: prepared.folder, windowsHide: true, windowsVerbatimArguments: true});
    child.stdout.on('data', chunk => send('log', chunk.toString('utf8')));
    child.stderr.on('data', chunk => send('log', chunk.toString('utf8')));
    child.on('error', error => { send('log', 'Could not start: ' + error.message + '\n'); });
    child.on('close', code => { child = null; send('done', {kind, code}); });
    return {ok: true};
  });
  ipcMain.handle('cancel', () => {
    if (!child) return {ok: false};
    spawn('taskkill', ['/pid', String(child.pid), '/t', '/f'], {windowsHide: true});
    return {ok: true};
  });
  ipcMain.handle('open-output', () => {
    try {
      const folder = path.join(prepareSource().folder, 'out');
      fs.mkdirSync(folder, {recursive: true});
      shell.openPath(folder);
      return {ok: true};
    } catch (error) { return {ok: false, error: error.message}; }
  });

  app.whenReady().then(() => {
    session.defaultSession.webRequest.onHeadersReceived((details, callback) => {
      callback({responseHeaders: {...details.responseHeaders, 'Content-Security-Policy': ["default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:"]}});
    });
    createWindow();
  });
  app.on('window-all-closed', () => app.quit());
}
