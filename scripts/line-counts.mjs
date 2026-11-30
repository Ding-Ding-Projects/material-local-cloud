// Counts lines in tracked source files and writes a small JSON summary (default: prints it).
// Usage: node scripts/line-counts.mjs [output.json]
import {execFileSync} from 'node:child_process';
import {readFileSync, writeFileSync, mkdirSync} from 'node:fs';
import path from 'node:path';

const binary = /\.(png|jpg|jpeg|gif|ico|pdf|zip|exe|dll|woff2?|ttf|nupkg)$/i;
const generated = /(^|\/)(package-lock\.json|dockview-core\.min\.js)$/;
const files = execFileSync('git', ['ls-files', '-z'], {encoding: 'utf8'}).split('\0').filter(Boolean);
const byExtension = {};
let total = 0, counted = 0;
for (const file of files) {
  if (binary.test(file) || generated.test(file)) continue;
  let text;
  try { text = readFileSync(file, 'utf8'); } catch { continue; }
  if (text.includes('\0')) continue;
  const lines = text === '' ? 0 : text.split('\n').length - (text.endsWith('\n') ? 1 : 0);
  const extension = path.extname(file).toLowerCase() || '(none)';
  byExtension[extension] = (byExtension[extension] || 0) + lines;
  total += lines;
  counted++;
}
const summary = {total, files: counted, byExtension};
const output = process.argv[2];
if (output) {
  mkdirSync(path.dirname(output), {recursive: true});
  writeFileSync(output, JSON.stringify(summary, null, 2) + '\n');
}
console.log(JSON.stringify(summary));
