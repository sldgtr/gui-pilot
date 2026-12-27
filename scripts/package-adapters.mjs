import { execFileSync } from 'node:child_process';
import { copyFileSync, mkdirSync, mkdtempSync, renameSync, rmSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = fileURLToPath(new URL('../', import.meta.url));
const dist = join(root, 'dist-adapters');
mkdirSync(dist, { recursive:true });
const lib = ['cdp','host','tools','workstation','dispatch'].map(x => 'lib/' + x + '.mjs');
const files = {
  codex: ['config.toml.example','SKILL.md'],
  'claude-code': ['.mcp.json','.claude-plugin/plugin.json','skills/gui-pilot/SKILL.md'],
  opencode: ['opencode.example.json','skills/gui-pilot/SKILL.md'],
  cursor: ['mcp.example.json'],
  dsh: ['package.json','index.js','cordis.patch.yml','locale/en.json','locale/zh.json',
    'icon.svg','README.md','README.en.md','LICENSE','tests/plugin.test.mjs',...lib]
};
for (const [client, entries] of Object.entries(files)) {
  const id = client === 'dsh' ? 'dsh-gui-pilot' : 'gui-pilot-' + client;
  const stage = mkdtempSync(join(dist, '.stage-'));
  const folder = join(dist,id);
  const copy = (src, dest = src) => {
    mkdirSync(dirname(join(stage,dest)), {recursive:true});
    copyFileSync(join(root,src),join(stage,dest));
  };
  try {
    for (const f of entries) copy('adapters/' + client + '/' + f, f);
    if (client !== 'dsh') {
      for (const f of ['LICENSE','README.md','README.zh-CN.md','SECURITY.md','THIRD_PARTY_NOTICES.md','scripts/setup-harness.mjs','scripts/setup-harness.ps1',
        'scripts/Register-Host.ps1','scripts/Enable-Workstation.ps1','scripts/download-host.mjs','skill/gui-pilot/SKILL.md','mcp/server.mjs',...lib.map(x=>'mcp/'+x)]) copy(f);
    }
    rmSync(folder, {recursive:true,force:true});
    renameSync(stage,folder);
    const zip = folder + '.zip';
    rmSync(zip,{force:true});
    execFileSync('tar.exe', ['-a','-cf',zip,'-C',folder,'.']);
    console.log(zip);
  } finally {
    rmSync(stage,{recursive:true,force:true});
  }
}
