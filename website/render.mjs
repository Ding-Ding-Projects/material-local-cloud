// Composes the documentation website from docs/, wiki/, README.md and ROADMAP.md.
//   node website/render.mjs [--out <folder>] [--offline] [--check]
// The output folder holds index.html (the whole interactive site), print.html (the source of the PDF edition)
// and every asset. Nothing is fetched from a remote address.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {render, plainText, slug} from './markdown.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.dirname(here);
const arg = name => { const i = process.argv.indexOf(name); return i >= 0 ? process.argv[i + 1] : null; };
const outDir = path.resolve(arg('--out') || path.join(root, '_site'));
const offline = process.argv.includes('--offline');
const REPOSITORY = 'Ding-Ding-Projects/material-local-cloud';
const SOURCE_URL = 'https://github.com/' + REPOSITORY + '/blob/main/';
const read = file => fs.readFileSync(file, 'utf8').replace(/\r\n/g, '\n');

// ---- sources -------------------------------------------------------------------------------------
const CATEGORIES = [
  ['overview', 'Overview'], ['guides', 'Guides'], ['features', 'Features'], ['services', 'Service status'],
  ['contributing', 'Contributing'], ['api', 'API collections'], ['wiki', 'Wiki'], ['roadmap', 'Roadmap'],
];
const GUIDE_ORDER = ['getting-started', 'connect-aws-cli', 'connect-sdk', 'permissions', 's3-to-lambda', 'install-and-update', 'build-from-source', 'privacy-and-safety'];
const files = [];
const add = (file, category) => { if (fs.existsSync(path.join(root, file))) files.push({file, category}); };
add('README.md', 'overview');
const listMd = dir => fs.existsSync(path.join(root, dir)) ? fs.readdirSync(path.join(root, dir)).filter(f => f.endsWith('.md')).sort() : [];
for (const name of listMd('docs/guides').sort((a, b) => {
  const rank = n => n === 'README.md' ? -1 : (GUIDE_ORDER.indexOf(n.replace(/\.md$/, '')) + 1 || 99);
  return rank(a) - rank(b) || a.localeCompare(b);
})) add('docs/guides/' + name, 'guides');
for (const [dir, category] of [['docs/features', 'features'], ['docs/parity', 'services'], ['docs/contributing', 'contributing'], ['docs/postman', 'api']]) {
  for (const name of listMd(dir).sort((a, b) => (a === 'README.md' ? -1 : b === 'README.md' ? 1 : a.localeCompare(b)))) add(dir + '/' + name, category);
}
for (const name of listMd('wiki')) add('wiki/' + name, 'wiki');
add('ROADMAP.md', 'roadmap');

const idOf = file => file.replace(/\.md$/i, '').replace(/^docs\//, '').toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '') || 'readme';
const byFile = new Map(files.map(f => [f.file, {...f, id: idOf(f.file), source: read(path.join(root, f.file))}]));
const docs = [...byFile.values()];

// ---- product features: a table made only from docs/parity/product-features.json ------------------
// Counts and rows are computed from the file, never typed by hand, so the page cannot claim more than the data does.
{
  const features = JSON.parse(read(path.join(root, 'docs/parity/product-features.json')));
  const NL = '\n';
  const cell = value => String(value || '').replace(/\|/g, '\\|').replace(/\s+/g, ' ').trim();
  const states = [['built', 'Built'], ['partial', 'Partial'], ['unbuilt', 'Unbuilt']];
  const count = key => features.filter(f => f.state === key).length;
  let md = '# Product features' + NL + NL + 'Every product feature the desktop app owes, with its honest state. The counts and tables on this page are generated from `docs/parity/product-features.json`; nothing here is written by hand.' + NL + NL;
  md += '| State | Features |' + NL + '| --- | --- |' + NL + states.map(([key, label]) => '| ' + label + ' | ' + count(key) + ' |').join(NL) + NL + '| Total | ' + features.length + ' |' + NL + NL;
  for (const [key, label] of states) {
    const rows = features.filter(f => f.state === key);
    md += '## ' + label + ' (' + rows.length + ')' + NL + NL;
    if (!rows.length) { md += 'None.' + NL + NL; continue; }
    md += '| Feature | What is missing or how it works | How it is checked |' + NL + '| --- | --- | --- |' + NL + rows.map(f => '| ' + cell(f.name) + ' | ' + cell(f.gap) + ' | ' + cell(f.check || 'No check recorded') + ' |').join(NL) + NL + NL;
  }
  const virtual = {file: 'docs/parity/product-features.json', category: 'services', id: 'product-features', source: md, virtual: true};
  const at = docs.findIndex(d => !['overview', 'guides', 'features', 'services'].includes(d.category));
  docs.splice(at < 0 ? docs.length : at, 0, virtual);
}
const brokenLinks = [];

function resolver(doc, mode) {
  return href => {
    if (/^https?:\/\//.test(href)) return {href, external: true};
    if (href.startsWith('#')) {
      const target = 'a-' + doc.id + '-' + slug(href.slice(1));
      return {href: mode === 'print' ? '#' + target : '#/docs/' + doc.id + '/' + target};
    }
    const [pathPart, fragment] = href.split('#');
    const resolved = path.posix.normalize(path.posix.join(path.posix.dirname(doc.file), pathPart));
    const target = byFile.get(resolved);
    if (target) {
      const anchor = fragment ? 'a-' + target.id + '-' + slug(fragment) : '';
      return {href: mode === 'print' ? '#' + (anchor || 'doc-' + target.id) : '#/docs/' + target.id + (anchor ? '/' + anchor : '')};
    }
    if (fs.existsSync(path.join(root, resolved))) return {href: SOURCE_URL + resolved, external: true};
    brokenLinks.push(doc.file + ' -> ' + href);
    return null;
  };
}
for (const doc of docs) {
  const title = (doc.source.match(/^# (.+)/m) || [])[1] || doc.file;
  doc.title = doc.id === 'readme' ? 'Overview' : title;
  doc.html = render(doc.source, {id: doc.id, resolve: resolver(doc, 'spa')});
  doc.printHtml = render(doc.source, {id: doc.id, resolve: resolver(doc, 'print')});
  doc.text = plainText(doc.html);
}

// ---- services ------------------------------------------------------------------------------------
const CATALOGUE = [
  ['s3', 'S3', 'Storage and data', ['s3']], ['dynamodb', 'DynamoDB', 'Storage and data', ['dynamodb']],
  ['iam', 'IAM and STS', 'Identity and protection', ['iam', 'sts']], ['kms', 'KMS', 'Identity and protection', ['kms']],
  ['secretsmanager', 'Secrets Manager', 'Identity and protection', ['secretsmanager', 'secrets']],
  ['sqs', 'SQS', 'Messaging and events', ['sqs']], ['sns', 'SNS', 'Messaging and events', ['sns']], ['eventbridge', 'EventBridge', 'Messaging and events', ['eventbridge']],
  ['lambda', 'Lambda', 'Compute', ['lambda']],
  ['cloudwatch', 'CloudWatch', 'Operations', ['cloudwatch', 'cloudwatchlogs', 'logs']], ['ssm', 'SSM Parameter Store', 'Operations', ['ssm', 'parameterstore', 'ssmparameterstore']],
  ['cloudformation', 'CloudFormation', 'Operations', ['cloudformation']],
];
const stem = file => path.posix.basename(file, '.md').toLowerCase().replace(/[^a-z0-9]+/g, '');
const parityDocs = docs.filter(d => d.category === 'services' && !d.virtual && stem(d.file) !== 'readme');
const claimed = new Set();
function sectionsOf(markdown) {
  const parts = {built: '', partial: '', unbuilt: ''};
  let key = null;
  for (const line of markdown.split('\n')) {
    const heading = line.match(/^##\s+(.+)/);
    if (heading) { const name = heading[1].trim().toLowerCase(); key = name in parts ? name : null; continue; }
    if (key) parts[key] += line + '\n';
  }
  return parts;
}
const services = CATALOGUE.map(([id, name, group, aliases]) => {
  const doc = parityDocs.find(d => aliases.includes(stem(d.file)));
  if (doc) claimed.add(doc.id);
  return {id, name, group, doc};
});
for (const doc of parityDocs.filter(d => !claimed.has(d.id))) services.push({id: stem(doc.file), name: doc.title.replace(/ parity$/i, ''), group: 'More services', doc});
const serviceData = services.map(service => {
  const sections = service.doc ? sectionsOf(service.doc.source) : {built: '', partial: '', unbuilt: ''};
  const status = {
    built: sections.built.trim().length > 0,
    partial: sections.partial.trim().length > 0,
    unbuilt: sections.unbuilt.trim().length > 0 || !service.doc,
  };
  const show = (label, key, text) => text.trim() ? '<section class="svc-section svc-' + key + '"><h3>' + label + '</h3>' + render(text, {id: 'svc-' + service.id + '-' + key, resolve: href => /^https?:/.test(href) ? {href, external: true} : null}) + '</section>' : '';
  const html = service.doc
    ? show('Built', 'built', sections.built) + show('Partial', 'partial', sections.partial) + show('Unbuilt', 'unbuilt', sections.unbuilt)
    : '<p>No parity record has been written for this service yet, so nothing about it is claimed as built.</p>';
  return {id: service.id, name: service.name, group: service.group, doc: service.doc ? service.doc.id : null, status, html};
});

// ---- the site ------------------------------------------------------------------------------------
const walkthroughs = JSON.parse(read(path.join(here, 'walkthroughs.json')));
const data = {
  repository: REPOSITORY,
  offline,
  categories: CATEGORIES.map(([id, label]) => ({id, label})),
  docs: docs.map(d => ({id: d.id, title: d.title, category: d.category, file: d.file, text: d.text})),
  services: serviceData.map(({html, ...rest}) => rest),
  walkthroughs,
};
const templates = docs.map(d => '<template data-article="' + d.id + '" id="doc-' + d.id + '">' + d.html + '</template>').join('\n') + '\n' +
  serviceData.map(s => '<template id="svc-' + s.id + '">' + s.html + '</template>').join('\n');
const template = read(path.join(here, 'template.html'));
const json = JSON.stringify(data).replace(/</g, '\\u003c');
let page = template.replace('<!--TEMPLATES-->', () => templates).replace('/*SITE_DATA*/', () => json);
if (offline) page = page.replace('<title>', '<title>[Offline] ');

// Empty the folder rather than remove it, so an editor or indexer holding the folder itself cannot stop a build.
fs.mkdirSync(outDir, {recursive: true});
for (const entry of fs.readdirSync(outDir)) fs.rmSync(path.join(outDir, entry), {recursive: true, force: true});
fs.mkdirSync(outDir, {recursive: true});
fs.writeFileSync(path.join(outDir, 'index.html'), page);
for (const name of ['site.css', 'site.js', 'regex.js', 'i18n.js', 'favicon.svg', 'social-preview.png', 'print.css']) {
  if (fs.existsSync(path.join(here, name))) fs.copyFileSync(path.join(here, name), path.join(outDir, name));
}
const dockSource = path.join(root, 'src', 'LocalCloud.Workspace', 'web');
fs.mkdirSync(path.join(outDir, 'vendor'), {recursive: true});
fs.copyFileSync(path.join(dockSource, 'dockview-core.min.js'), path.join(outDir, 'vendor', 'dockview-core.min.js'));
fs.copyFileSync(path.join(dockSource, 'dockview-LICENCE.md'), path.join(outDir, 'vendor', 'dockview-LICENCE.md'));
fs.writeFileSync(path.join(outDir, '.nojekyll'), '');

// The print edition: one linear document with a cover, a linked table of contents and every article.
const tocRows = CATEGORIES.map(([cat, label]) => {
  const inCat = docs.filter(d => d.category === cat);
  if (!inCat.length) return '';
  return '<h3 class="toc-category">' + label + '</h3><ul class="toc">' + inCat.map(d => '<li><a href="#doc-' + d.id + '">' + d.title.replace(/[<>&]/g, '') + '</a></li>').join('') + '</ul>';
}).join('');
const printBody = docs.map(d => '<section class="doc" id="doc-' + d.id + '"><p class="doc-kind">' + (CATEGORIES.find(c => c[0] === d.category) || [0, ''])[1] + '</p>' + d.printHtml.replace(/^<h1 id="([^"]+)">/, '<h1 id="$1" class="doc-title">') + '</section>').join('\n');
const serviceRows = serviceData.map(s => '<tr><td>' + s.name + '</td><td>' + (s.status.built ? 'Built operations listed' : 'None built') + '</td><td>' + (s.status.partial ? 'Yes' : 'No') + '</td><td>' + (s.status.unbuilt ? 'Yes' : 'No') + '</td></tr>').join('');
const print = `<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Material Local Cloud documentation</title><link rel="stylesheet" href="print.css"></head>
<body>
<section class="cover"><h1 class="cover-title">Material Local Cloud</h1><p class="cover-sub">Documentation, phone edition</p><p>A local, AWS-compatible cloud for Windows. In development. Not affiliated with Amazon Web Services.</p><p class="muted">Every article and wiki page, ${docs.length} in all. Tap an entry in the contents to jump to it.</p></section>
<section class="toc-page" id="contents"><h2 class="toc-title">Contents</h2>${tocRows}</section>
<section class="doc" id="service-summary"><p class="doc-kind">Service status</p><h1 class="doc-title" id="service-summary-title">Service summary</h1><p>Which service guides list built, partial and unbuilt operations.</p><div class="table-wrap"><table><thead><tr><th>Service</th><th>Built</th><th>Partial</th><th>Unbuilt</th></tr></thead><tbody>${serviceRows}</tbody></table></div></section>
${printBody}
</body></html>`;
fs.writeFileSync(path.join(outDir, 'print.html'), print);

console.log('Site composed in ' + outDir + ': ' + docs.length + ' articles, ' + services.length + ' services' + (offline ? ', offline' : '') + '.');
if (brokenLinks.length) {
  console.error('Unresolved links:\n  ' + brokenLinks.join('\n  '));
  process.exitCode = 1;
}
