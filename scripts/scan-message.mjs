// Refuses a commit message that carries wording reserved for private conversation.
import {existsSync, readFileSync} from 'node:fs';
import {homedir} from 'node:os';
import path from 'node:path';

const source = path.join(homedir(), '.agents', 'skills', 'agent-global-memory', 'scripts', 'vocabulary-dictionary.json');
if (!existsSync(source)) {
  console.log('SKIP: private dictionary unavailable.');
  process.exit(0);
}
const text = readFileSync(process.argv[2], 'utf8').replace(/^#.*$/gm, '').replace(/Ding[- ]Ding[- ]Projects/gi, '');
const allowed = new Set(['slop machine', 'job experience document', 'job experience documents', 'hong kong dim sum']);
const terms = JSON.parse(readFileSync(source, 'utf8')).terms
  .filter((t) => t.proseOnly)
  .flatMap((t) => [...t.alias.split(' / '), ...String(t.plural || '').split(/ \(| -- |; /)[0].split(' / ')])
  .map((t) => t.trim())
  .filter((t) => t.length > 2 && !/^(n\/a|not specified|none)/i.test(t) && !allowed.has(t.toLowerCase()));
const escape = (t) => t.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
// Single ordinary words are refused as well: a message never needs them, and rewording costs nothing.
const hit = terms.find((t) => new RegExp('(?<![A-Za-z0-9_])' + escape(t) + '(?![A-Za-z0-9_])', 'iu').test(text));
if (hit) {
  console.error('The commit message needs different wording.');
  process.exit(1);
}
