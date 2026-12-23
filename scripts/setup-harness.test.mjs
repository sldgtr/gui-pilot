import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { tmpdir } from 'node:os';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

function fixture(t) {
  const dir = mkdtempSync(join(tmpdir(), 'pilot-'));
  t.after(() => rmSync(dir, {recursive:true, force:true}));
  const read = path => readFileSync(join(dir,path),'utf8');
  const run = (...args) => spawnSync(process.execPath,
    [fileURLToPath(new URL('setup-harness.mjs',import.meta.url)), ...args],
    {cwd:dir, encoding:'utf8', env:{...process.env, GUI_PILOT_HOME:join(dir,'GuiPilot','app'), LOCALAPPDATA:dir, USERPROFILE:dir, HOME:dir}});
  return {dir, read, run};
}
test('preview, apply all, copy skills, repeat without changes', t => {
  const {dir,read,run} = fixture(t);
  const preview = run();
  assert.match(preview.stdout,/dsh plugin/);
  assert.deepEqual(readdirSync(dir),[]);
  for (let i=0;i<2;i++) {
    const result = run('--apply','--skill');
    assert.equal(result.status,0,result.stderr);
    assert.doesNotMatch(result.stdout,/Backup/);
  }
  assert.match(read('.codex/config.toml'),/mcp_servers\.gui-pilot/);
  assert.equal(JSON.parse(read('.config/opencode/opencode.json')).mcp['gui-pilot'].type,'local');
  for (const path of ['.claude.json','.cursor/mcp.json','.gemini/settings.json','.codeium/windsurf/mcp_config.json'])
    assert.equal(JSON.parse(read(path)).mcpServers['gui-pilot'].command,'node');
  for (const path of ['.codex','.claude','.config/opencode','.gemini'])
    assert.match(read(path+'/skills/gui-pilot/SKILL.md'),/gui_status/);
});
test('custom config preserves neighbors and backs up original bytes', t => {
  const {dir,read,run} = fixture(t);
  for (const [name,file,source] of [['claude','.mcp.json','{"keep":42}'],
    ['codex','config.toml','[mcp_servers.gui-pilot]\ncommand="old"\nargs=[]\n[other]\nkeep=42']]) {
    writeFileSync(join(dir,file),source);
    const result = run('--harness',name,'--config',file,'--apply');
    assert.equal(result.status,0,result.stderr);
    assert.match(read(file),/keep/);
    assert.doesNotMatch(read(file),/old"/);
    const folder = 'GuiPilot/config-backups';
    const backup = readdirSync(join(dir,folder)).find(x=>x.startsWith(file+'.'));
    assert.equal(read(join(folder,backup)),source);
  }
});
test('reject malformed JSON and ambiguous targets without writing', t => {
  const {dir,read,run} = fixture(t);
  writeFileSync(join(dir,'bad.json'),'{');
  for (const name of ['claude','all','dsh','other'])
    assert.notEqual(run('--harness',name,'--config','bad.json','--apply').status,0);
  assert.equal(read('bad.json'),'{');
});
