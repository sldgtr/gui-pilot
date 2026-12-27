import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdtempSync, readdirSync, readFileSync, rmSync, mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { download } from './download-host.mjs';

const cli = fileURLToPath(new URL('../bin/gui-pilot.mjs', import.meta.url));
const handshake = '{"jsonrpc":"2.0","id":1,"method":"initialize"}\n{"jsonrpc":"2.0","id":2,"method":"tools/list"}\n';

function fixture(t) {
  const dir = mkdtempSync(join(tmpdir(), 'pilot-cli-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const root = join(dir, 'custom app');
  const env = { ...process.env, LOCALAPPDATA: dir, HOME: dir, USERPROFILE: dir, GUI_PILOT_HOME: root };
  const run = (...args) => spawnSync(process.execPath, args, { env, encoding: 'utf8', input: handshake, timeout: 8000 });
  return { dir, root, exe: join(root, 'host', 'GuiPilot.Host.exe'), run };
}

test('setup, host preview and doctor leave an empty profile untouched', t => {
  const { dir, run } = fixture(t);
  for (const args of [[], ['install-host'], ['setup','--dry-run','--download-host']]) {
    const r = run(cli, ...args);
    assert.equal(r.status, 0, r.stderr);
    assert.ok(r.stdout.includes('https://github.com/sldgtr/gui-pilot/releases/download/v1.3.1/GuiPilot.Host.exe'));
    assert.match(r.stdout, /custom app/);
  }
  assert.notEqual(run(cli,'setup','--dry-run','--apply').status, 0);
  assert.notEqual(run(cli,'doctor','--apply').status, 0);
  assert.match(run(cli,'doctor').stdout, /offline or unauthorized/);
  assert.deepEqual(readdirSync(dir), []);
});

test('existing host is preserved, persistent bridge and npm stdio give clean MCP responses', t => {
  const { dir, root, exe, run } = fixture(t);
  mkdirSync(join(root,'host'), {recursive:true});
  writeFileSync(exe,'fixture');
  const setup = run(cli,'setup','--harness','gemini','--download-host','--apply');
  assert.equal(setup.status, 0, setup.stderr);
  assert.equal(readFileSync(exe,'utf8'),'fixture');
  assert.equal(run(cli,'setup','--harness','codex','--apply').status, 0);
  const report = run(cli,'doctor').stdout;
  assert.match(report, /gemini configured/);
  assert.match(report, /codex configured/);
  assert.match(report, /windsurf missing/);
  const server = JSON.parse(readFileSync(join(dir,'.gemini/settings.json'))).mcpServers['gui-pilot'].args[0];
  for (const result of [run(cli,'mcp'), run(server)]) {
    assert.equal(result.status, 0, result.stderr);
    const [init,list] = result.stdout.trim().split('\n').map(JSON.parse);
    assert.equal(init.result.serverInfo.version,'1.3.1');
    assert.ok(list.result.tools.some(tool => tool.name === 'gui_snapshot'));
  }
});

test('404 fallback pins checksum to the resolved release and refuses overwrite', async t => {
  const { exe } = fixture(t);
  const hash = createHash('sha256').update('MZfixture').digest('hex');
  const request = async url => {
    if (url.pathname.includes('/v1.3.1/')) return new Response(null,{status:404});
    if (url.pathname.endsWith('/latest')) return Response.json({tag_name:'v1.3.2'});
    assert.match(url.pathname,/\/v1\.3\.2\//);
    return new Response(url.pathname.endsWith('.txt') ? hash+'  GuiPilot.Host.exe\r\n' : 'MZfixture');
  };
  await download(exe,request);
  await assert.rejects(download(exe,request),{code:'EEXIST'});
  assert.equal(readFileSync(exe,'utf8'),'MZfixture');
});

test('fail closed on insecure redirects, bad checksums and server errors', async t => {
  const { dir } = fixture(t);
  const path = join(dir,'dest');
  for (const url of ['http://github.com/x','https://github.com.example.com/x'])
    await assert.rejects(download(path,async()=>Response.redirect(url)),/Untrusted/);
  await assert.rejects(download(path,async()=>new Response(null,{status:503})),/503/);
  await assert.rejects(download(path,async url=>new Response(url.pathname.endsWith('.txt')
    ? '0'.repeat(64)+'  GuiPilot.Host.exe' : 'MZbad')),/mismatch/);
  assert.deepEqual(readdirSync(dir),[]);
});
