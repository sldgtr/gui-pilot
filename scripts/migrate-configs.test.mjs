import test from 'node:test';
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, writeFileSync, readdirSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const script = fileURLToPath(new URL('migrate-configs.mjs', import.meta.url));

test('migration requires a target and explicit apply, preserves unrelated data and backs up once', t => {
  const dir = mkdtempSync(join(tmpdir(), 'pilot-test-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const root = join(dir, 'custom dir');
  const file = join(dir, 'client.json');
  const original = '{"other":42,"mcpServers":{"existing":{}}}';
  writeFileSync(file, original);
  const run = (...args) => spawnSync(process.execPath, [script, ...args], {
    encoding: 'utf8', env: { ...process.env, LOCALAPPDATA: dir, USERPROFILE: dir, GUI_PILOT_HOME: root }
  });
  const snippet = JSON.parse(run().stdout).mcpServers['desktop-control'];
  assert.deepEqual(snippet, { command: 'node', args: [join(root, 'mcp', 'server.mjs')] });
  assert.notEqual(run('--apply').status, 0);
  assert.equal(run('--config', file).status, 0);
  assert.equal(readFileSync(file, 'utf8'), original);
  assert.deepEqual(readdirSync(dir), ['client.json']);
  assert.equal(run('--config', file, '--apply').status, 0);
  assert.deepEqual(JSON.parse(readFileSync(file, 'utf8')), {
    other: 42, mcpServers: { existing: {}, 'desktop-control': snippet }
  });
  assert.match(run('--config', file, '--apply').stdout, /already configured/);
  const backups = join(dir, 'GuiPilot', 'config-backups');
  const entries = readdirSync(backups);
  assert.equal(entries.length, 1);
  assert.equal(readFileSync(join(backups, entries[0], 'explicit.json'), 'utf8'), original);
});

test('explicit TOML config accepts an install root override', t => {
  const dir = mkdtempSync(join(tmpdir(), 'pilot-toml-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const file = join(dir, 'config.toml');
  writeFileSync(file, '[mcp_servers.desktop-control]\nurl = "http://localhost"\n[other]\nx = 1\n');
  const result = spawnSync(process.execPath, [script, '--install-root', dir, '--config', file, '--apply'], {
    encoding: 'utf8', env: { ...process.env, LOCALAPPDATA: dir, USERPROFILE: dir }
  });
  assert.equal(result.status, 0, result.stderr);
  const config = readFileSync(file, 'utf8');
  assert.ok(config.includes(JSON.stringify(join(dir, 'mcp', 'server.mjs'))));
  assert.match(config, /command = "node"/);
  assert.doesNotMatch(config, /url =/);
  assert.ok(config.endsWith('[other]\nx = 1\n'));
});
