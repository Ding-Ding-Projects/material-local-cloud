// Installs the protected rule data for the publication language check. The data comes from the
// PUBLICATION_LANGUAGE_DATA environment variable only; nothing is printed, logged or written outside the target folder.
// Accepted forms: the protected transport {schemaVersion, encoding: 'gzip+base64', payload}, the decoded envelope
// {schemaVersion, dictionary, publicSafePhrases}, a bare dictionary {terms}, or any of those as base64 (optionally gzip-compressed).
import {gunzipSync} from 'node:zlib';
import {mkdirSync, writeFileSync} from 'node:fs';
import path from 'node:path';

const MAX_BYTES = 8 * 1024 * 1024;
const target = process.argv[2];
const raw = process.env.PUBLICATION_LANGUAGE_DATA;
const fail = message => { console.error(message); process.exit(1); };
if (!target) fail('A target folder is required.');
if (!raw || raw.length > MAX_BYTES * 2) fail('The rule data is missing or too large.');
const decode = value => {
  let text = String(value).trim();
  if (!text.startsWith('{')) {
    let bytes = Buffer.from(text, 'base64');
    if (bytes.length > 2 && bytes[0] === 0x1f && bytes[1] === 0x8b) bytes = gunzipSync(bytes, {maxOutputLength: MAX_BYTES});
    text = bytes.toString('utf8');
  }
  return JSON.parse(text);
};
let data;
try {
  data = decode(raw);
  // The protected transport wraps the envelope in gzip+base64; unwrap it, then take the dictionary out of the envelope.
  if (data && data.encoding === 'gzip+base64' && typeof data.payload === 'string') data = decode(data.payload);
  if (data && data.dictionary && typeof data.dictionary === 'object') data = data.dictionary;
} catch { fail('The rule data could not be decoded.'); }
if (!data || !Array.isArray(data.terms) || data.terms.length === 0) fail('The rule data has no terms.');
const folder = path.join(target, '.agents', 'skills', 'agent-global-memory', 'scripts');
mkdirSync(folder, {recursive: true});
writeFileSync(path.join(folder, 'vocabulary-dictionary.json'), JSON.stringify(data));
console.log('Rule data installed: ' + data.terms.length + ' entries.');
