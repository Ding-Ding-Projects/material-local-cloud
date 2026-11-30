'use strict';
// Portable offline reader for the Material Local Cloud documentation. The complete site is bundled;
// nothing is fetched. Only the bundled files can be loaded, and every other address opens nowhere.
const {app, BrowserWindow, Menu, shell} = require('electron');
const fs = require('node:fs');
const path = require('node:path');
const {pathToFileURL} = require('node:url');

function siteFolder() {
  const packaged = path.join(process.resourcesPath || '', 'site');
  if (fs.existsSync(path.join(packaged, 'index.html'))) return packaged;
  return path.join(__dirname, '..', '..', 'out', 'docs', 'site');
}

const probe = process.argv.indexOf('--site-info');
if (probe !== -1 && process.argv[probe + 1]) {
  // Writes the bundled page count for release checks; opens no window.
  try {
    const folder = siteFolder();
    const index = fs.readFileSync(path.join(folder, 'index.html'), 'utf8');
    fs.writeFileSync(process.argv[probe + 1], JSON.stringify({folder: path.basename(folder), articles: (index.match(/data-article="/g) || []).length, bytes: index.length}));
    app.exit(0);
  } catch (error) {
    console.error(error.message);
    app.exit(1);
  }
} else if (process.argv.includes('--pdf')) {
  // Prints the phone-size edition: --pdf <print.html> <output.pdf>. Opens no visible window.
  const at = process.argv.indexOf('--pdf');
  const input = process.argv[at + 1];
  const output = process.argv[at + 2];
  app.whenReady().then(async () => {
    try {
      const win = new BrowserWindow({show: false, webPreferences: {sandbox: true, contextIsolation: true}});
      await win.loadFile(input);
      const pdf = await win.webContents.printToPDF({
        preferCSSPageSize: true, printBackground: true, generateTaggedPDF: true, generateDocumentOutline: true,
      });
      fs.writeFileSync(output, pdf);
      app.exit(0);
    } catch (error) {
      console.error(error.message);
      app.exit(1);
    }
  });
} else {
  const root = pathToFileURL(siteFolder()).href;
  app.whenReady().then(() => {
    const win = new BrowserWindow({
      width: 1280, height: 860, minWidth: 360, minHeight: 480,
      title: 'Material Local Cloud documentation',
      webPreferences: {contextIsolation: true, nodeIntegration: false, sandbox: true, spellcheck: false},
    });
    Menu.setApplicationMenu(Menu.buildFromTemplate([
      {label: 'View', submenu: [{role: 'resetZoom'}, {role: 'zoomIn'}, {role: 'zoomOut'}, {type: 'separator'}, {role: 'togglefullscreen'}]},
    ]));
    win.webContents.setWindowOpenHandler(({url}) => {
      // Links to the project on the web open in the person's browser; everything else is refused.
      if (/^https:\/\//.test(url)) shell.openExternal(url);
      return {action: 'deny'};
    });
    win.webContents.on('will-navigate', (event, url) => {
      if (!url.startsWith(root)) event.preventDefault();
    });
    win.loadURL(root + '/index.html');
  });
  app.on('window-all-closed', () => app.quit());
}
