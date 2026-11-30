// Fetches the two typefaces the desktop app ships, checks every download against a pinned SHA-256 and writes them with their
// licences to src/LocalCloud.Desktop/Assets/Fonts. Both are licensed under the SIL Open Font License 1.1.
// Run: node scripts/vendor-fonts.mjs   (add --check to verify the committed files without downloading)
import { createHash } from 'node:crypto';
import { mkdirSync, mkdtempSync, readFileSync, writeFileSync, existsSync, copyFileSync, rmSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { tmpdir } from 'node:os';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const out = join(root, 'src', 'LocalCloud.Desktop', 'Assets', 'Fonts');
const sha = (b) => createHash('sha256').update(b).digest('hex');

// Roboto Flex (variable) from the Google Fonts repository; JetBrains Mono 2.304 from the project's release archive.
const downloads = [
  { name: 'RobotoFlex.ttf', sha: '9b523f7d82593df0107173849ebb8c817471a1df4b4fb2c3cbf40cfd810c8281',
    url: 'https://github.com/google/fonts/raw/main/ofl/robotoflex/RobotoFlex%5BGRAD%2CXOPQ%2CXTRA%2CYOPQ%2CYTAS%2CYTDE%2CYTFI%2CYTLC%2CYTUC%2Copsz%2Cslnt%2Cwdth%2Cwght%5D.ttf' },
  { name: 'RobotoFlex-OFL.txt', sha: '9cbaed04b20c853f99840efe5dc96956f6f6120ed83a0ade35f9281a2b63e5d0', url: 'https://github.com/google/fonts/raw/main/ofl/robotoflex/OFL.txt' },
];
const archive = { url: 'https://github.com/JetBrains/JetBrainsMono/releases/download/v2.304/JetBrainsMono-2.304.zip', sha: '6f6376c6ed2960ea8a963cd7387ec9d76e3f629125bc33d1fdcd7eb7012f7bbf' };
// Files taken from the archive, pinned individually so a changed archive cannot slip a different font in.
const fromArchive = [
  { path: 'fonts/ttf/JetBrainsMono-Regular.ttf', name: 'JetBrainsMono-Regular.ttf', sha: 'a0bf60ef0f83c5ed4d7a75d45838548b1f6873372dfac88f71804491898d138f' },
  { path: 'fonts/ttf/JetBrainsMono-Medium.ttf', name: 'JetBrainsMono-Medium.ttf', sha: '31c92d01a8a08528b718a43addf0ad3df0af2ca4b7b3290a452f70f358e14d3d' },
  { path: 'fonts/ttf/JetBrainsMono-Bold.ttf', name: 'JetBrainsMono-Bold.ttf', sha: '5590990c82e097397517f275f430af4546e1c45cff408bde4255dad142479dcb' },
  { path: 'OFL.txt', name: 'JetBrainsMono-OFL.txt', sha: '30f0c136e3c88e422d0791acd97238870f9054a9729bc34cf2ff0d4ed8cac4ad' },
];

// curl is used for downloads: it follows the system proxy and certificate store where Node's fetch can time out.
function download(url) { return execFileSync('curl', ['-sSL', '--fail', '--retry', '3', url], { maxBuffer: 64 * 1024 * 1024 }); }

function fail(message) { console.error('FAIL: ' + message); process.exit(1); }

if (process.argv.includes('--check')) {
  for (const f of [...downloads, ...fromArchive]) {
    const file = join(out, f.name);
    if (!existsSync(file)) fail(f.name + ' is missing');
    if (sha(readFileSync(file)) !== f.sha) fail(f.name + ' does not match its pinned SHA-256');
  }
  console.log('PASS: every vendored font matches its pinned SHA-256');
  process.exit(0);
}

mkdirSync(out, { recursive: true });
const temp = mkdtempSync(join(tmpdir(), 'mlc-fonts-'));
try {
  for (const d of downloads) {
    const bytes = download(d.url);
    if (sha(bytes) !== d.sha) fail(d.name + ': downloaded bytes do not match the pinned SHA-256 (' + sha(bytes) + ')');
    writeFileSync(join(out, d.name), bytes);
    console.log('ok   ' + d.name);
  }
  const zip = download(archive.url);
  if (sha(zip) !== archive.sha) fail('JetBrains Mono archive does not match the pinned SHA-256 (' + sha(zip) + ')');
  const zipPath = join(temp, 'jb.zip');
  writeFileSync(zipPath, zip);
  // Relative names with cwd set, so GNU tar never reads a drive letter as a host.
  // The Windows system tar reads zip files; GNU tar on a PATH ahead of it does not.
  const windowsTar = process.env.SystemRoot ? join(process.env.SystemRoot, 'System32', 'tar.exe') : null;
  execFileSync(windowsTar && existsSync(windowsTar) ? windowsTar : 'tar', ['-xf', 'jb.zip', ...fromArchive.map((f) => f.path)], { cwd: temp });
  for (const f of fromArchive) {
    const extracted = join(temp, f.path);
    if (sha(readFileSync(extracted)) !== f.sha) fail(f.name + ': extracted file does not match its pinned SHA-256');
    copyFileSync(extracted, join(out, f.name));
    console.log('ok   ' + f.name);
  }
  console.log('PASS: fonts written to ' + out);
} finally {
  rmSync(temp, { recursive: true, force: true });
}
