import test from 'node:test';
import assert from 'node:assert/strict';
import { apply, name, inject } from '../index.js';
import { tools } from '../lib/tools.mjs';

const allowed = new Set('type oneOf properties required additionalProperties items enum const description title default examples'.split(' '));
function validate(schema) {
  assert.ok(schema && typeof schema === 'object' && !Array.isArray(schema));
  for (const key of Object.keys(schema)) assert.ok(allowed.has(key),key);
  if ('oneOf' in schema) {
    assert.ok(!('type' in schema) && schema.oneOf.length >= 2);
    schema.oneOf.forEach(validate);
  } else {
    assert.equal(typeof schema.type,'string');
    assert.ok(['string','boolean','integer','number','object','array','null'].includes(schema.type));
  }
  if (schema.type === 'object') assert.equal(typeof schema.additionalProperties,'boolean');
  for (const child of Object.values(schema.properties ?? {})) validate(child);
  for (const field of schema.required ?? []) assert.ok(Object.hasOwn(schema.properties,field));
  if (schema.type === 'array') validate(schema.items);
  if ('additionalProperties' in schema && typeof schema.additionalProperties !== 'boolean')
    validate(schema.additionalProperties);
}
function registry(config, attachments) {
  const map = new Map();
  apply({attachments, tools:{register(tool) {
    assert.ok(!map.has(tool.name));
    validate(tool.parameters);
    validate(tool.output.schema);
    assert.equal(typeof tool.execute,'function');
    map.set(tool.name, tool);
  }}},config);
  return map;
}
test('Cordis registers every canonical tool once with strict schemas', () => {
  assert.equal(name,'dsh-gui-pilot');
  assert.deepEqual(inject,['tools']);
  const map = registry();
  assert.equal(map.size,23);
  assert.ok(map.has('gui_release'));
  assert.deepEqual([...map.keys()],tools.map(t=>t.name).filter(n=>/^(gui|cdp|workstation)_/.test(n)));
  assert.deepEqual(map.get('gui_type').parameters.required,['text']);
  assert.deepEqual(map.get('gui_windows').output.render({}, {windows:[]}),[{type:'text',text:'{"windows":[]}'}]);
});
test('reject remote endpoints and cancelled work before dispatch', async () => {
  assert.throws(()=>registry({hostUrl:'http://example.com'}),/local/);
  await assert.rejects(registry().get('gui_click').execute({}, {signal:AbortSignal.abort()}),{name:'AbortError'});
});

test('authenticated loopback dispatch and image attachment projection', async t => {
  const { createServer } = await import('node:http');
  const { once } = await import('node:events');
  const { mkdtempSync, writeFileSync, rmSync } = await import('node:fs');
  const { tmpdir } = await import('node:os');
  const { join } = await import('node:path');
  const { main } = await import('../lib/host.mjs');
  const folder = mkdtempSync(join(tmpdir(),'pilot-'));
  const previous = main.tokenFile;
  main.tokenFile = join(folder,'fixture');
  t.after(() => { main.tokenFile = previous; rmSync(folder,{recursive:true,force:true}); });
  const nonce = crypto.randomUUID();
  writeFileSync(main.tokenFile,nonce);
  const requests = [];
  const server = createServer((req,res) => {
    requests.push([req.method,req.url,req.headers.authorization]);
    req.resume();
    res.end(JSON.stringify(req.url === '/health' ? {host:'gui-pilot'} : {path:'shot.png',imageBase64:'YWJj'}));
  });
  server.listen(0,'127.0.0.1');
  await once(server,'listening');
  t.after(()=>server.close());
  const registered = registry({hostUrl:'http://127.0.0.1:'+server.address().port},{
    async saveImage({data,mediaType}) { return {size:data.length,mediaType}; }
  });
  const tool = registered.get('gui_screenshot');
  const result = await tool.execute({});
  assert.deepEqual(requests,[['GET','/health','Bearer ' + nonce],['POST','/api/gui_screenshot','Bearer ' + nonce]]);
  requests.length = 0;
  await registered.get('gui_release').execute({});
  assert.deepEqual(requests,[['GET','/health','Bearer ' + nonce],['POST','/api/gui_release','Bearer ' + nonce]]);
  assert.deepEqual(tool.output.render({},result)[1],{type:'image',attachment:{size:3,mediaType:'image/png'}});
});

test('CDP without global WebSocket keeps HTTP discovery and explains the upgrade', async t => {
  const { cdp } = await import('../lib/cdp.mjs');
  const original = Object.getOwnPropertyDescriptor(globalThis, 'WebSocket');
  t.after(() => {
    if (original) Object.defineProperty(globalThis, 'WebSocket', original);
    else delete globalThis.WebSocket;
  });
  Object.defineProperty(globalThis, 'WebSocket', { configurable:true, value:undefined });
  const fetch = t.mock.method(globalThis, 'fetch', async () => Response.json([
    { type:'page', id:'fixture', webSocketDebuggerUrl:'ws://127.0.0.1:9222/devtools/page/fixture' }
  ]));
  const { targets } = await cdp('cdp_targets', {}, {}, {});
  assert.equal(targets[0].id, 'fixture');
  for (const name of ['cdp_snapshot','cdp_act']) {
    await assert.rejects(cdp(name, {action:'screenshot'}, {}, {}), {
      code:'cdp_websocket_unavailable', message:/WebSocket.*Node[.]js 22/
    });
  }
  assert.equal(fetch.mock.callCount(), 1);
});
