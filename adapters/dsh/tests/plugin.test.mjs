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
  const tool = registry({hostUrl:'http://127.0.0.1:'+server.address().port},{
    async saveImage({data,mediaType}) { return {size:data.length,mediaType}; }
  }).get('gui_screenshot');
  const result = await tool.execute({});
  assert.deepEqual(requests,[['GET','/health','Bearer ' + nonce],['POST','/api/gui_screenshot','Bearer ' + nonce]]);
  assert.deepEqual(tool.output.render({},result)[1],{type:'image',attachment:{size:3,mediaType:'image/png'}});
});
