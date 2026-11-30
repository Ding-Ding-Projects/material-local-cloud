// Generates one Postman collection per service plus a master collection from scripts/postman-services.json.
//   node scripts/make-postman.mjs [--out docs/postman] [--check]
// Requests use AWS Signature Version 4 through collection variables that are empty in the files.
import fs from 'node:fs';
import path from 'node:path';
import {fileURLToPath} from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.dirname(here);
const arg = name => { const i = process.argv.indexOf(name); return i >= 0 ? process.argv[i + 1] : null; };
const outDir = path.resolve(arg('--out') || path.join(root, 'docs', 'postman'));
const check = process.argv.includes('--check');
const {services} = JSON.parse(fs.readFileSync(path.join(here, 'postman-services.json'), 'utf8'));

const variables = [
  {key: 'endpoint', value: '', description: 'Local endpoint printed by mlc env, for example http://127.0.0.1:port'},
  {key: 'region', value: '', description: 'Region from mlc env'},
  {key: 'accessKeyId', value: '', description: 'Dummy access key id from mlc env'},
  {key: 'secretAccessKey', value: '', description: 'Dummy secret from mlc env; never save a real secret here'},
];
const auth = service => ({type: 'awsv4', awsv4: [
  {key: 'accessKey', value: '{{accessKeyId}}', type: 'string'},
  {key: 'secretKey', value: '{{secretAccessKey}}', type: 'string'},
  {key: 'region', value: '{{region}}', type: 'string'},
  {key: 'service', value: service.signingName, type: 'string'},
]});
function item(service, op) {
  const url = {raw: '{{endpoint}}/', host: ['{{endpoint}}'], path: ['']};
  if (service.protocol === 'json') {
    return {name: op.name, request: {method: 'POST', auth: auth(service), url,
      header: [{key: 'Content-Type', value: `application/x-amz-json-${service.jsonVersion}`}, {key: 'X-Amz-Target', value: `${service.target}.${op.name}`}],
      body: {mode: 'raw', raw: JSON.stringify(op.body, null, 2), options: {raw: {language: 'json'}}}}};
  }
  const params = {Action: op.name, Version: service.version, ...op.params};
  return {name: op.name, request: {method: 'POST', auth: auth(service), url,
    header: [{key: 'Content-Type', value: 'application/x-www-form-urlencoded'}],
    body: {mode: 'urlencoded', urlencoded: Object.entries(params).map(([key, value]) => ({key, value, type: 'text'}))}}};
}
const schema = 'https://schema.getpostman.com/json/collection/v2.1.0/collection.json';
const collection = (name, description, items) => ({info: {name, description, schema}, variable: variables, item: items});
const outputs = new Map();
for (const service of services) {
  outputs.set(`${service.id}.postman_collection.json`, collection(`Material Local Cloud, ${service.name}`, `Example ${service.name} requests for the local endpoint. Which operations the engine implements is listed in docs/parity.`, service.operations.map(op => item(service, op))));
}
outputs.set('material-local-cloud.postman_collection.json', collection('Material Local Cloud, all services', 'Every service collection in one file. Fill the collection variables from mlc env.',
  services.map(service => ({name: service.name, item: service.operations.map(op => item(service, op))}))));

fs.mkdirSync(outDir, {recursive: true});
let stale = 0;
for (const [name, value] of outputs) {
  const text = JSON.stringify(value, null, 2) + '\n';
  const file = path.join(outDir, name);
  if (check) { if (!fs.existsSync(file) || fs.readFileSync(file, 'utf8') !== text) { stale++; console.error('Out of date: ' + name); } }
  else fs.writeFileSync(file, text);
}
if (check) process.exit(stale ? 1 : 0);
console.log(`Wrote ${outputs.size} collections to ${outDir}.`);
