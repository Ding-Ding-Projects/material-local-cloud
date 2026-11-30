// Packs the complete source of the current commit into one gzip file the build tool embeds.
// Layout (before gzip): 4-byte big-endian manifest length, manifest JSON, then every file's bytes in manifest order.
// Usage: node companions/pack-source.mjs <output-file>
import {execFileSync} from 'node:child_process';
import {existsSync, readFileSync, writeFileSync, mkdirSync, statSync} from 'node:fs';
import {createHash} from 'node:crypto';
import {gzipSync} from 'node:zlib';
import path from 'node:path';

const output = process.argv[2];
if (!output) { console.error('Usage: node companions/pack-source.mjs <output-file>'); process.exit(2); }
let source, names;
if (!existsSync('.git') && existsSync('EMBEDDED-SOURCE.json')) {
  // Rebuilding from an unpacked copy: pack exactly the files it was given.
  const embedded = JSON.parse(readFileSync('EMBEDDED-SOURCE.json', 'utf8'));
  source = embedded.source;
  names = embedded.files.map(f => f.path);
} else {
  source = execFileSync('git', ['rev-parse', 'HEAD'], {encoding: 'utf8'}).trim();
  names = execFileSync('git', ['ls-files', '-co', '--exclude-standard', '-z'], {encoding: 'utf8'}).split('\0').filter(Boolean);
}
const unique = [...new Set(names)].filter(name => existsSync(name) && statSync(name).isFile()).sort();
if (unique.length === 0 || !/^[0-9a-f]{40}$/.test(source)) { console.error('No source inventory or no valid commit.'); process.exit(1); }
const files = [], buffers = [];
for (const name of unique) {
  const bytes = readFileSync(name);
  files.push({path: name.split('\\').join('/'), size: bytes.length, sha256: createHash('sha256').update(bytes).digest('hex')});
  buffers.push(bytes);
}
const manifest = Buffer.from(JSON.stringify({source, files}), 'utf8');
const header = Buffer.alloc(4);
header.writeUInt32BE(manifest.length);
mkdirSync(path.dirname(output), {recursive: true});
writeFileSync(output, gzipSync(Buffer.concat([header, manifest, ...buffers]), {level: 9}));
console.log(`Packed ${files.length} files of commit ${source.slice(0, 12)} into ${output}.`);
