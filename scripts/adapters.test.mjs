import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, readdirSync } from 'node:fs';

test('native runtime and bundled skills match the source', () => {
  const read = file => readFileSync(new URL('../'+file,import.meta.url),'utf8').replaceAll('\r\n','\n');
  for (const file of readdirSync(new URL('../mcp/lib/',import.meta.url)).filter(f=>f.endsWith('.mjs')))
    assert.equal(read('mcp/lib/'+file),read('adapters/dsh/lib/'+file));
  for (const dir of ['codex','claude-code/skills/gui-pilot','opencode/skills/gui-pilot'])
    assert.equal(read('skill/gui-pilot/SKILL.md'),read('adapters/'+dir+'/SKILL.md'));
});

test('npm bridge includes the optional Windows Sandbox helper documented in DESIGN', () => {
  const manifest = JSON.parse(readFileSync(new URL('../package.json', import.meta.url), 'utf8'));
  const helper = 'scripts/Enable-Workstation.ps1';
  assert.ok(manifest.files.includes(helper));
  assert.match(readFileSync(new URL('../' + helper, import.meta.url), 'utf8'), /#Requires -RunAsAdministrator/i);
});
