// Renders social-preview.png (1280 x 640) from a real capture of the desktop app and the feature counts in docs/parity.
//   node scripts/make-social-preview.mjs <capture.png> [output.png]
// The capture must be a genuine capture of the built app; nothing is drawn to imitate one. Electron from the
// documentation reader renders the page, so no other image tool is needed.
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import {spawnSync} from 'node:child_process';
import {fileURLToPath, pathToFileURL} from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const capture = path.resolve(process.argv[2] || '');
const output = path.resolve(process.argv[3] || path.join(root, 'social-preview.png'));
if (!process.argv[2] || !fs.existsSync(capture)) { console.error('Usage: make-social-preview.mjs <capture.png> [output.png]'); process.exit(2); }
const electron = path.join(root, 'companions', 'docs-reader', 'node_modules', 'electron', 'dist', process.platform === 'win32' ? 'electron.exe' : 'electron');
if (!fs.existsSync(electron)) { console.error('Electron is not installed in companions/docs-reader (run npm ci there).'); process.exit(2); }

const features = JSON.parse(fs.readFileSync(path.join(root, 'docs', 'parity', 'product-features.json'), 'utf8'));
const count = state => features.filter(f => f.state === state).length;
const work = fs.mkdtempSync(path.join(os.tmpdir(), 'mlc-social-'));
fs.copyFileSync(capture, path.join(work, 'capture.png'));
fs.writeFileSync(path.join(work, 'index.html'), `<!doctype html><meta charset="utf-8"><style>
html,body{margin:0;width:1280px;height:640px;background:#1a1a24;color:#fff;font-family:"Segoe UI Variable Display","Segoe UI",sans-serif;overflow:hidden}
.copy{position:absolute;left:56px;top:70px;width:470px}
h1{font-size:68px;line-height:1.08;margin:0 0 28px;font-weight:700}
p{font-size:26px;line-height:1.4;color:#c9c9e0;margin:0 0 24px}
.facts{font-size:20px;color:#a9a9c4}
.note{position:absolute;left:56px;bottom:40px;font-size:19px;color:#8a8aa8;width:430px}
.shot{position:absolute;left:540px;top:86px;width:700px;border-radius:6px;box-shadow:0 12px 40px #0008;border:1px solid #6a5acd}
</style><div class="copy"><h1>Material Local Cloud</h1><p>A local, AWS-compatible cloud for Windows. No account, no internet.</p>
<div class="facts">${features.length} features tracked: ${count('built')} built, ${count('partial')} partial, ${count('unbuilt')} unbuilt</div></div>
<img class="shot" src="capture.png"><div class="note">In development. Not affiliated with Amazon Web Services.</div>`);
fs.writeFileSync(path.join(work, 'main.js'), `const {app,BrowserWindow}=require('electron');const fs=require('fs');const path=require('path');
app.disableHardwareAcceleration();
app.whenReady().then(async()=>{const w=new BrowserWindow({show:false,width:1280,height:640,useContentSize:true,webPreferences:{offscreen:false}});
await w.loadFile(path.join(__dirname,'index.html'));await new Promise(r=>setTimeout(r,500));
let img=await w.webContents.capturePage();const s=img.getSize();if(s.width!==1280)img=img.resize({width:1280,height:640,quality:'best'});
fs.writeFileSync(process.argv[process.argv.length-1],img.toPNG());app.exit(0);}).catch(e=>{console.error(e);app.exit(1);});`);
const result = spawnSync(electron, [path.join(work, 'main.js'), output], {stdio: 'inherit'});
fs.rmSync(work, {recursive: true, force: true});
if (result.status !== 0) { console.error('Rendering failed.'); process.exit(1); }
console.log(`Social preview written to ${output}`);
