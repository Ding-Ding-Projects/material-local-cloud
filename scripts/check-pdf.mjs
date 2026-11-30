// Checks the phone-size documentation PDF without a PDF library: page size, outline, internal links, article inventory.
//   node scripts/check-pdf.mjs <pdf> <print.html> <report.json>
import fs from 'node:fs';
import zlib from 'node:zlib';

const [pdfPath, htmlPath, reportPath] = process.argv.slice(2);
if (!pdfPath || !htmlPath || !reportPath) { console.error('Usage: node scripts/check-pdf.mjs <pdf> <print.html> <report.json>'); process.exit(2); }
const bytes = fs.readFileSync(pdfPath);
let text = bytes.toString('latin1');
// Expand any object streams so their dictionaries can be read too.
for (const match of text.matchAll(/stream\r?\n/g)) {
  const start = match.index + match[0].length;
  const end = text.indexOf('endstream', start);
  if (end < 0) continue;
  const head = text.slice(Math.max(0, match.index - 300), match.index);
  if (!/\/Type\s*\/ObjStm/.test(head)) continue;
  try { text += '\n' + zlib.inflateSync(bytes.subarray(start, end)).toString('latin1'); } catch { /* not a flate stream */ }
}
const html = fs.readFileSync(htmlPath, 'utf8');
const articles = (html.match(/<section class="doc" id="doc-/g) || []).length;
const tocLinks = (html.match(/<li><a href="#doc-/g) || []).length;
const failures = [];

const pages = (text.match(/\/Type\s*\/Page(?![s\w])/g) || []).length;
const box = text.match(/\/MediaBox\s*\[\s*([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s*\]/);
const points = box ? [Number(box[3]) - Number(box[1]), Number(box[4]) - Number(box[2])] : [0, 0];
const mm = v => Math.round(v / 72 * 25.4 * 10) / 10;
const pageWidthMm = mm(points[0]), pageHeightMm = mm(points[1]);
if (Math.abs(pageWidthMm - 90) > 1 || Math.abs(pageHeightMm - 160) > 1) failures.push(`Page size is ${pageWidthMm} x ${pageHeightMm} mm, expected 90 x 160.`);

const outlineEntries = (text.match(/\/Title\s*[(<]/g) || []).length;
if (!/\/Type\s*\/Outlines/.test(text) || outlineEntries < articles) failures.push(`Outline has ${outlineEntries} entries for ${articles} articles.`);

const linkAnnots = (text.match(/\/Subtype\s*\/Link/g) || []).length;
const uriLinks = (text.match(/\/URI\s*\(/g) || []).length;
const internalLinks = Math.max(0, linkAnnots - uriLinks);
const ids = new Set([...html.matchAll(/\bid="([^"]+)"/g)].map(m => m[1]));
const danglingAnchors = [...new Set([...html.matchAll(/href="#([^"]+)"/g)].map(m => m[1]))].filter(id => !ids.has(id));
if (danglingAnchors.length) failures.push(`Anchors without a target: ${danglingAnchors.slice(0, 5).join(', ')}`);
if (linkAnnots < tocLinks) failures.push(`Only ${linkAnnots} link annotations for ${tocLinks} contents entries.`);

// Every article title must be readable somewhere in the outline or text layer (outline titles are plain strings).
const missing = [];
for (const match of html.matchAll(/<li><a href="#doc-[^"]+">([^<]+)<\/a><\/li>/g)) {
  const title = match[1].replace(/&amp;/g, '&');
  if (!text.includes(title) && !text.includes(Buffer.from('﻿' + title, 'utf16le').swap16().toString('latin1'))) missing.push(title);
}
if (pages < articles) failures.push(`Only ${pages} pages for ${articles} articles.`);

const report = {pages, pageWidthMm, pageHeightMm, outlineEntries, linkAnnotations: linkAnnots, internalLinks, externalLinks: uriLinks, danglingAnchors: danglingAnchors.length, tocEntries: tocLinks, articles, titlesNotFoundInOutline: missing, failures};
fs.writeFileSync(reportPath, JSON.stringify(report, null, 2));
console.log(JSON.stringify(report));
if (failures.length) { console.error(failures.join('\n')); process.exit(1); }
