// Writes docs/changelog.json (schema material-local-cloud/changelog, version 1) from the real git history.
// Commit subjects are copied unchanged. Each commit is grouped under the oldest tag that contains it, and
// commits after the newest tag are grouped as Unreleased. The build runs this before the desktop publish so the
// installed app can show its changelog with no checkout present.
import { execFileSync } from 'node:child_process';
import { writeFileSync, mkdirSync } from 'node:fs';
import { dirname, resolve } from 'node:path';

const out = resolve(process.argv[2] ?? 'docs/changelog.json');
const git = (...args) => execFileSync('git', args, { encoding: 'utf8', maxBuffer: 256 * 1024 * 1024 }).trim();
const lines = (text) => (text ? text.split('\n').filter(Boolean) : []);
const entries = (range) => lines(git('log', '--no-merges', '--date=short', '--format=%H%x09%ad%x09%s', range)).map((line) => {
  const [sha, date, ...subject] = line.split('\t');
  return { sha, date, subject: subject.join('\t') };
});

const tags = lines(git('tag', '--list', 'v*', '--sort=creatordate')).filter((t) => /^v\d+\.\d+\.\d+/.test(t));
const groups = [];
let previous = null;
for (const tag of tags) {
  const range = previous ? `${previous}..${tag}` : tag;
  const date = git('log', '-1', '--date=short', '--format=%ad', tag);
  groups.push({ version: tag, date, unreleased: false, entries: entries(range) });
  previous = tag;
}
const head = entries(previous ? `${previous}..HEAD` : 'HEAD');
if (head.length) groups.push({ version: 'Unreleased', date: head[0].date, unreleased: true, entries: head });

const document = {
  schema: 'material-local-cloud/changelog',
  version: 1,
  repository: 'Ding-Ding-Projects/material-local-cloud',
  note: `Generated from git history on ${new Date().toISOString().slice(0, 10)}. Subjects are the original commit subjects.`,
  groups: groups.filter((g) => g.entries.length).reverse(),
};
mkdirSync(dirname(out), { recursive: true });
writeFileSync(out, JSON.stringify(document, null, 2) + '\n');
console.log(`Changelog: ${document.groups.length} groups, ${document.groups.reduce((n, g) => n + g.entries.length, 0)} commits -> ${out}`);
