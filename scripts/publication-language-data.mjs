// Installs the protected rule data for the publication language check. The data comes from the
// PUBLICATION_LANGUAGE_DATA environment variable only; nothing is printed, logged or written outside the target folder.
// Accepted forms: raw JSON, base64 JSON, or base64 of gzip-compressed JSON.
import {gunzipSync} from 'node:zlib';
import {mkdirSync, writeFileSync} from 'node:fs';
import path from 'node:path';

const MAX_BYTES = 8 * 1024 * 1024;
const target = process.argv[2];
const raw = process.env.PUBLICATION_LANGUAGE_DATA;
const fail = message => { console.error(message); process.exit(1); };
if (!target) fail('A target folder is required.');
if (!raw || raw.length > MAX_BYTES * 2) fail('The rule data is missing or too large.');
let text = raw.trim();
if (!text.startsWith('{')) {
  let bytes = Buffer.from(text, 'base64');
  if (bytes.length > 2 && bytes[0] === 0x1f && bytes[1] === 0x8b) bytes = gunzipSync(bytes, {maxOutputLength: MAX_BYTES});
  text = bytes.toString('utf8');
}
let data;
try { data = JSON.parse(text); } catch { fail('The rule data is not valid JSON.'); }
if (!data || !Array.isArray(data.terms) || data.terms.length === 0) fail('The rule data has no terms.');
const folder = path.join(target, '.agents', 'skills', 'agent-global-memory', 'scripts');
mkdirSync(folder, {recursive: true});
writeFileSync(path.join(folder, 'vocabulary-dictionary.json'), JSON.stringify(data));
console.log('Rule data installed: ' + data.terms.length + ' entries.');
