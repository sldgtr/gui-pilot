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
