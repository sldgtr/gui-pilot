import { existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from 'node:fs';
import { join, resolve, dirname, basename } from 'node:path';
import { fileURLToPath } from 'node:url';
import { homedir, release } from 'node:os';
import { randomUUID } from 'node:crypto';
import { parseArgs } from 'node:util';

const { values: flags, positionals } = parseArgs({ allowPositionals: true, options: {
  'dry-run': { type: 'boolean' }, 'download-host': { type: 'boolean' },
  harness: { type: 'string', default: 'all' }, config: { type: 'string' },
  apply: { type: 'boolean' }, skill: { type: 'boolean' },
  'install-root': { type: 'string' }
}});
const [command = 'setup'] = positionals;
if (positionals.length > 1 || !['setup','install-host','doctor'].includes(command))
  throw Error('Expected setup, install-host or doctor');
if (flags.apply && (flags['dry-run'] || command === 'doctor')) throw Error('Conflicting write flags');
const npmBundle = existsSync(new URL('../package.json', import.meta.url));
const home = homedir();
const data = join(process.env.LOCALAPPDATA || join(home, 'AppData', 'Local'), 'GuiPilot');
const bundle = fileURLToPath(new URL('../', import.meta.url));
const root = resolve(flags['install-root'] || process.env.GUI_PILOT_HOME ||
  process.env.GUI_PILOT_INSTALL_ROOT || (npmBundle || existsSync(join(bundle, 'scripts/install.ps1')) ? join(data, 'app') : bundle));
const server = join(root, 'mcp', 'server.mjs');
const targets = {
  codex: ['.codex/config.toml', '.codex'],
  claude: ['.claude.json', '.claude'],
  opencode: ['.config/opencode/opencode.json', '.config/opencode'],
  cursor: ['.cursor/mcp.json'], windsurf: ['.codeium/windsurf/mcp_config.json'],
  gemini: ['.gemini/settings.json', '.gemini'], dsh: []
};
const names = flags.harness === 'all' ? Object.keys(targets) : [flags.harness];
if (!Object.hasOwn(targets, names[0]) || (flags.config && (names.length !== 1 || names[0] === 'dsh')))
  throw Error('Choose codex, claude, opencode, cursor, windsurf, gemini, dsh or all. --config requires one MCP client.');

const codexEntry = /^\s*\[mcp_servers\.(?:gui-pilot|"gui-pilot"|'gui-pilot')\]\s*(?:#.*)?$/;

function mergeToml(source, snippet) {
  if (/("{3}|'{3})/.test(source)) throw Error('Merge multiline TOML manually');
  const lines = source.split(/\r?\n/);
  const start = lines.findIndex(line => codexEntry.test(line));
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

const host = join(root, 'host', 'GuiPilot.Host.exe');
if (command === 'doctor') {
  const { healthy, main } = await import('../mcp/lib/host.mjs');
  console.log(process.platform === 'win32' ? 'Windows' : 'Unsupported: ' + process.platform, release(), process.arch);
  console.log('Host:', host, existsSync(host) ? 'present' : 'missing');
  console.log('Health:', await healthy(main) ? 'online' : 'offline or unauthorized');
  for (const name of names) {
    if (name === 'dsh') { console.log('dsh: check the selected profile manually'); continue; }
    const file = resolve(flags.config || join(home, targets[name][0]));
    try {
      const source = readFileSync(file, 'utf8').replace(/^\uFEFF/, '');
      const configured = name === 'codex'
        ? source.split(/\r?\n/).some(line => codexEntry.test(line))
        : JSON.parse(source)?.[name === 'opencode' ? 'mcp' : 'mcpServers']?.['gui-pilot'];
      console.log(name, configured ? 'configured' : 'no entry', file);
    } catch (error) { console.log(name, error.code === 'ENOENT' ? 'missing' : 'unreadable', file); }
  }
} else {
  await setup();
}

async function setup() {
  const changes = [];
  function plan(file, transform) {
    const old = existsSync(file) ? readFileSync(file) : null;
    const next = Buffer.from(transform(old?.toString('utf8').replace(/^\uFEFF/, '') ?? ''));
    if (!next.equals(old ?? Buffer.alloc(0))) changes.push({ file, old, next });
  }
  for (const name of command === 'install-host' ? [] : names) {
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
    if (flags.skill && skill) {
      const dest = join(home, skill, 'skills/gui-pilot/SKILL.md');
      console.log('Skill:', dest);
      plan(dest, () => readFileSync(join(bundle, npmBundle ? 'skills' : 'skill', 'gui-pilot/SKILL.md')));
    }
  }
  if (npmBundle && command === 'setup') {
    console.log('Local MCP bridge:', server);
    for (const file of ['server.mjs', 'lib/host.mjs', 'lib/cdp.mjs', 'lib/dispatch.mjs', 'lib/tools.mjs', 'lib/workstation.mjs'])
      plan(join(root, 'mcp', file), () => readFileSync(join(bundle, 'mcp', file)));
  }
  if (command === 'install-host' || flags['download-host'] || (!flags.apply && npmBundle && !existsSync(host))) {
    if (command === 'setup' && !flags['download-host']) console.log('Optional with --download-host:');
    const { install } = await import('./download-host.mjs');
    await install(host, flags.apply);
  } else if (!existsSync(host)) console.log('Host missing. Run gui-pilot install-host --apply.');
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
}
