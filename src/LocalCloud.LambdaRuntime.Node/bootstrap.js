'use strict';
// Node.js entry point for the local Lambda service. It speaks the Lambda Runtime API on the loopback
// address the engine passes in AWS_LAMBDA_RUNTIME_API (host:port/token) and never opens another connection.
const http = require('http');
const fs = require('fs');
const path = require('path');
const { pathToFileURL } = require('url');

const api = process.env.AWS_LAMBDA_RUNTIME_API || '';
const slash = api.indexOf('/');
const hostPort = slash < 0 ? api : api.slice(0, slash);
const basePath = slash < 0 ? '' : api.slice(slash);
const [hostName, portText] = hostPort.split(':');
const agent = new http.Agent({ keepAlive: true, maxSockets: 4 });
let deadline = 0;

function request(method, route, headers, body) {
  return new Promise((resolve, reject) => {
    const req = http.request({ host: hostName, port: Number(portText), method, path: basePath + route, headers: headers || {}, agent }, res => {
      const chunks = [];
      res.on('data', c => chunks.push(c));
      res.on('end', () => resolve({ status: res.statusCode, headers: res.headers, body: Buffer.concat(chunks) }));
    });
    req.on('error', reject);
    if (body) req.write(body);
    req.end();
  });
}

function errorBody(e) {
  if (e instanceof Error) {
    return { errorType: e.name || 'Error', errorMessage: e.message, trace: String(e.stack || '').split('\n').slice(1).map(s => s.trim()) };
  }
  return { errorType: typeof e, errorMessage: String(e), trace: [] };
}

function nearestModuleType(file) {
  let dir = path.dirname(file);
  for (;;) {
    const candidate = path.join(dir, 'package.json');
    if (fs.existsSync(candidate)) {
      try { return JSON.parse(fs.readFileSync(candidate, 'utf8')).type === 'module'; } catch { return false; }
    }
    const parent = path.dirname(dir);
    if (parent === dir) return false;
    dir = parent;
  }
}

async function loadHandler() {
  const spec = process.env._HANDLER || '';
  const m = /^([^.]+)\.(.+)$/.exec(spec);
  if (!m) throw Object.assign(new Error(`Bad handler '${spec}'`), { name: 'Runtime.MalformedHandlerName' });
  const root = process.env.LAMBDA_TASK_ROOT;
  const stem = path.resolve(root, m[1]);
  if (!stem.startsWith(path.resolve(root))) throw Object.assign(new Error(`Bad handler '${spec}'`), { name: 'Runtime.MalformedHandlerName' });
  const file = ['.js', '.mjs', '.cjs'].map(x => stem + x).find(f => fs.existsSync(f));
  if (!file) throw Object.assign(new Error(`Cannot find module '${m[1]}'`), { name: 'Runtime.ImportModuleError' });
  let mod;
  try {
    if (file.endsWith('.mjs') || (file.endsWith('.js') && nearestModuleType(file))) mod = await import(pathToFileURL(file).href);
    else {
      try { mod = require(file); }
      catch (e) { if (e && e.code === 'ERR_REQUIRE_ESM') mod = await import(pathToFileURL(file).href); else throw e; }
    }
  } catch (e) {
    if (e && e.name === 'Runtime.ImportModuleError') throw e;
    throw Object.assign(e instanceof Error ? e : new Error(String(e)), { name: 'Runtime.ImportModuleError' });
  }
  let target = mod;
  for (const part of m[2].split('.')) target = target == null ? undefined : target[part];
  if (typeof target !== 'function') {
    throw Object.assign(new Error(`${m[1]}.${m[2]} is undefined or not exported`), { name: 'Runtime.HandlerNotFound' });
  }
  return target;
}

function buildContext(h) {
  const json = v => { try { return v ? JSON.parse(v) : undefined; } catch { return undefined; } };
  return {
    callbackWaitsForEmptyEventLoop: true,
    functionName: process.env.AWS_LAMBDA_FUNCTION_NAME,
    functionVersion: process.env.AWS_LAMBDA_FUNCTION_VERSION,
    invokedFunctionArn: h['lambda-runtime-invoked-function-arn'],
    memoryLimitInMB: process.env.AWS_LAMBDA_FUNCTION_MEMORY_SIZE,
    awsRequestId: h['lambda-runtime-aws-request-id'],
    logGroupName: process.env.AWS_LAMBDA_LOG_GROUP_NAME,
    logStreamName: process.env.AWS_LAMBDA_LOG_STREAM_NAME,
    identity: json(h['lambda-runtime-cognito-identity']),
    clientContext: json(h['lambda-runtime-client-context']),
    getRemainingTimeInMillis: () => Math.max(0, deadline - Date.now()),
  };
}

function call(fn, event, context) {
  return new Promise((resolve, reject) => {
    let settled = false;
    const done = (e, v) => { if (settled) return; settled = true; if (e) reject(e); else resolve(v); };
    context.succeed = v => done(null, v);
    context.fail = e => done(e instanceof Error ? e : new Error(String(e)));
    context.done = (e, v) => done(e, v);
    let r;
    try { r = fn(event, context, (e, v) => done(e, v)); } catch (e) { return done(e); }
    if (r && typeof r.then === 'function') r.then(v => done(null, v), e => done(e));
    else if (fn.length < 3) done(null, r);
  });
}

function marker(id) {
  return new Promise(resolve => process.stdout.write('\u0001MLC-END ' + id + '\n', () => resolve()));
}

async function main() {
  let handler;
  try { handler = await loadHandler(); }
  catch (e) {
    await request('POST', '/2018-06-01/runtime/init/error', { 'Content-Type': 'application/json', 'Lambda-Runtime-Function-Error-Type': e.name || 'Runtime.InitError' }, Buffer.from(JSON.stringify(errorBody(e))));
    process.exit(1);
  }
  for (;;) {
    const next = await request('GET', '/2018-06-01/runtime/invocation/next');
    const id = next.headers['lambda-runtime-aws-request-id'];
    deadline = Number(next.headers['lambda-runtime-deadline-ms']);
    if (next.headers['lambda-runtime-trace-id']) process.env._X_AMZN_TRACE_ID = next.headers['lambda-runtime-trace-id'];
    let result, failure, ok = true;
    try {
      const event = next.body.length === 0 ? null : JSON.parse(next.body.toString('utf8'));
      result = await call(handler, event, buildContext(next.headers));
    } catch (e) { ok = false; failure = e; }
    let payload;
    if (ok) {
      try { payload = Buffer.from(result === undefined ? 'null' : JSON.stringify(result)); }
      catch (e) { ok = false; failure = Object.assign(e instanceof Error ? e : new Error(String(e)), { name: 'Runtime.MarshalError' }); }
    }
    await marker(id);
    if (ok) await request('POST', `/2018-06-01/runtime/invocation/${id}/response`, { 'Content-Type': 'application/json' }, payload);
    else await request('POST', `/2018-06-01/runtime/invocation/${id}/error`, { 'Content-Type': 'application/json', 'Lambda-Runtime-Function-Error-Type': (failure && failure.name) || 'Error' }, Buffer.from(JSON.stringify(errorBody(failure))));
  }
}

main().catch(e => { process.stderr.write(String(e && e.stack || e) + '\n'); process.exit(1); });
