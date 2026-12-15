import { existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from 'node:fs';
import { join, resolve, dirname, basename } from 'node:path';
import { fileURLToPath } from 'node:url';
import { homedir } from 'node:os';
import { randomUUID } from 'node:crypto';
import { parseArgs } from 'node:util';

const { values: flags } = parseArgs({ options: {
  harness: { type: 'string', default: 'all' }, config: { type: 'string' },
  apply: { type: 'boolean' }, skill: { type: 'boolean' },
  'install-root': { type: 'string' }
}});
const home = homedir();
const data = join(process.env.LOCALAPPDATA || join(home, 'AppData', 'Local'), 'GuiPilot');
const bundle = fileURLToPath(new URL('../', import.meta.url));
const root = resolve(flags['install-root'] || process.env.GUI_PILOT_HOME ||
  process.env.GUI_PILOT_INSTALL_ROOT || (existsSync(join(bundle, 'scripts/install.ps1')) ? join(data, 'app') : bundle));
const server = join(root, 'mcp', 'server.mjs');
const targets = {
  codex: ['.codex/config.toml', '.codex'],
  claude: ['.claude.json', '.claude'],
  opencode: ['.config/opencode/opencode.json', '.config/opencode'],
  cursor: ['.cursor/mcp.json'], dsh: []
};
const names = flags.harness === 'all' ? Object.keys(targets) : [flags.harness];
if (!Object.hasOwn(targets, names[0]) || (flags.config && (names.length !== 1 || names[0] === 'dsh')))
  throw Error('Choose codex, claude, opencode, cursor, dsh or all. --config requires one MCP client.');

function mergeToml(source, snippet) {
  if (/("{3}|'{3})/.test(source)) throw Error('Merge multiline TOML manually');
  const lines = source.split(/\r?\n/);
  const header = /^\s*\[mcp_servers\.(?:gui-pilot|"gui-pilot"|'gui-pilot')\]\s*(?:#.*)?$/;
  const start = lines.findIndex(line => header.test(line));
  if (lines.some((line, i) => i !== start && /^\s*(?:\[.*mcp_servers.*gui-pilot|mcp_servers\s*[.=])/.test(line)))
    throw Error('Ambiguous TOML. Merge manually.');
  if (start < 0) return source.trimEnd() + (source.trim() ? '\n\n' : '') + snippet;
  let end = start + 1;
  while (end < lines.length && !/^\s*\[/.test(lines[end])) end++;
  const keep = lines.slice(start + 1, end).filter(line => {
    if (/^\s*(command|args)\s*=/.test(line)) {
      if (/^\s*args/.test(line) && !/\]\s*(#.*)?$/.test(line)) throw Error('Merge multiline args manually');
      return false;
    }
    if (/^\s*["'](args|command)["']/.test(line)) throw Error('Merge quoted keys manually');
    return true;
  });
  return [...lines.slice(0, start), snippet.trimEnd(), ...keep, ...lines.slice(end)].join('\n');
}

const changes = [];
function plan(file, transform) {
  const old = existsSync(file) ? readFileSync(file) : null;
  const next = Buffer.from(transform(old?.toString('utf8').replace(/^\uFEFF/, '') ?? ''));
  if (!next.equals(old ?? Buffer.alloc(0))) changes.push({ file, old, next });
}
for (const name of names) {
  if (name === 'dsh') {
    console.log('DSH (manual): dsh plugin --profile <name> add <absolute-path-to-dsh-gui-pilot>\nOr configure @deepseek-ai/dsh-mcp-client with:',
      JSON.stringify({command:'node',args:[server]}));
    continue;
  }
  const [config, skill] = targets[name];
  const file = resolve(flags.config || join(home, config));
  const toml = name === 'codex';
  if (toml ? !/\.toml$/i.test(file) : !/\.json$/i.test(file)) throw Error('Unexpected config extension');
  const key = name === 'opencode' ? 'mcp' : 'mcpServers';
  const entry = name === 'opencode' ? { type: 'local', command: ['node', server], enabled: true }
    : { command: 'node', args: [server] };
  const snippet = toml ? '[mcp_servers.gui-pilot]\ncommand = "node"\nargs = ' + JSON.stringify([server]) + '\n'
    : JSON.stringify({[key]:{'gui-pilot':entry}}, null, 2);
  console.log(name, file, '\n' + snippet);
  plan(file, source => {
    if (toml) return mergeToml(source, snippet);
    let obj;
    try { obj = source.trim() ? JSON.parse(source) : {}; }
    catch { throw Error('Invalid JSON in ' + file + '. Merge manually.'); }
    for (const item of [obj, obj?.[key] ?? {}])
      if (!item || typeof item !== 'object' || Array.isArray(item)) throw Error('Expected JSON object');
    obj[key] ??= {};
    obj[key]['gui-pilot'] = entry;
    return JSON.stringify(obj, null, 2) + '\n';
  });
  if (flags.skill && skill) plan(join(home, skill, 'skills/gui-pilot/SKILL.md'),
    () => readFileSync(new URL('../skill/gui-pilot/SKILL.md', import.meta.url)));
}
if (!flags.apply) console.log('Preview only. Add --apply to save, --skill to copy supported skills.');
else for (const {file, old, next} of changes) {
  const id = randomUUID();
  if (old) {
    const backup = join(data, 'config-backups', basename(file) + '.' + id + '.bak');
    mkdirSync(dirname(backup), {recursive:true});
    writeFileSync(backup, old, {flag:'wx', mode:0o600});
    console.log('Backup', backup);
  }
  mkdirSync(dirname(file), {recursive:true});
  const temp = file + '.' + id + '.tmp';
  writeFileSync(temp, next, {flag:'wx', mode:0o600});
  renameSync(temp, file);
  console.log('Updated', file);
}
