import { mkdir, readdir, readFile, writeFile, copyFile, rename, rm, stat } from 'node:fs/promises';
import { join, basename, resolve } from 'node:path';

import { parseArgs } from 'node:util';
import { homedir } from 'node:os';

const { values } = parseArgs({ options: {
  'install-root': { type: 'string' }, config: { type: 'string' },
  t3: { type: 'boolean' }, apply: { type: 'boolean' }
} });
const home = homedir();
const local = process.env.LOCALAPPDATA;
const pilot = resolve(values['install-root'] || process.env.GUI_PILOT_HOME || process.env.GUI_PILOT_INSTALL_ROOT || join(process.env.LOCALAPPDATA, 'GuiPilot', 'app'), 'mcp', 'server.mjs');
if (!values.config && !values.t3) {
  if (values.apply) throw new Error('--apply requires --config <file> or --t3');
  console.log(JSON.stringify({ mcpServers: { 'desktop-control': { command: 'node', args: [pilot] } } }, null, 2));
  process.exitCode = 0;
} else {
  await migrate();
}

async function migrate() {
  const providers = join(home, '.t3', 'userdata', 'providers', 'antigravity');
  const backup = join(local, 'GuiPilot', 'config-backups', new Date().toISOString().replace(/[:.]/g, '-'));

  function jsonPatch(raw, group, kind) {
    const document = JSON.parse(raw);
    const collection = document[group] ?? {};
    if (!collection || typeof collection !== 'object' || Array.isArray(collection)) throw new Error('Invalid ' + group);
    const previous = collection['desktop-control'];
    const next = { ...previous };
    if (kind === 'OpenCode') {
      delete next.url;
      delete next.headers;
      next.type = 'local';
      next.command = ['node', pilot];
      next.enabled = previous?.enabled ?? true;
    } else {
      delete next.url;
      delete next.headers;
      delete next.serverUrl;
      if (kind === 'Claude' || next.type) next.type = 'stdio';
      next.command = 'node';
      next.args = [pilot];
    }
    if (JSON.stringify(previous) === JSON.stringify(next)) return { content: raw, verb: 'already configured' };
    // Locate the member through JSON tokens so unrelated settings retain their formatting and comments are never discarded.
    const tokens = [...raw.matchAll(/"(?:[^"\\]|\\.)*"|[{}\[\]:,]|-?(?:\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)|true|false|null/g)];
    let cursor = 0;
    function parse() {
      const first = tokens[cursor++];
      const node = { start: first.index, end: first.index + first[0].length };
      if (first[0] === '{') {
        node.members = new Map();
        while (tokens[cursor][0] !== '}') {
          const key = JSON.parse(tokens[cursor++][0]);
          cursor++;
          const member = parse();
          if (node.members.has(key)) throw new Error('Duplicate JSON key ' + key);
          node.members.set(key, member);
          if (tokens[cursor][0] === ',') cursor++;
        }
        node.end = tokens[cursor++].index + 1;
      } else if (first[0] === '[') {
        while (tokens[cursor][0] !== ']') {
          parse();
          if (tokens[cursor][0] === ',') cursor++;
        }
        node.end = tokens[cursor++].index + 1;
      }
      return node;
    }
    const root = parse();
    const scope = root.members.get(group);
    const entry = scope?.members?.get('desktop-control');
    const nl = raw.includes('\r\n') ? '\r\n' : '\n';
    const format = (value, depth) => JSON.stringify(value, null, 2).replace(/\n/g, nl + ' '.repeat(depth));
    let content;
    if (entry) content = raw.slice(0, entry.start) + format(next, 4) + raw.slice(entry.end);
    else if (scope?.members) content = insert(scope, 'desktop-control', next, 4);
    else if (!scope) content = insert(root, group, { 'desktop-control': next }, 2);
    else throw new Error('Invalid JSON group ' + group);
    JSON.parse(content);
    return { content, verb: previous ? 'replace' : 'add' };

    function insert(node, key, value, depth) {
      const close = node.end - 1;
      const last = [...node.members.values()].at(-1);
      const position = last?.end ?? close;
      const pad = ' '.repeat(depth);
      const member = pad + JSON.stringify(key) + ': ' + format(value, depth);
      const suffix = raw.slice(position, close);
      return raw.slice(0, position) + (last ? ',' : '') + nl + member +
        (suffix.trim() ? suffix : nl + ' '.repeat(depth - 2)) + raw.slice(close);
    }
  }

  function tomlPatch(raw) {
    const nl = raw.includes('\r\n') ? '\r\n' : '\n';
    const header = /^\s*\[mcp_servers\.(?:desktop-control|"desktop-control"|'desktop-control')\][ \t]*(?:#.*)?$/m;
    const match = header.exec(raw);
    const command = 'command = "node"';
    const args = 'args = [' + JSON.stringify(pilot) + ']';
    if (!match) return { content: raw.trimEnd() + nl + nl + '[mcp_servers.desktop-control]' + nl + command + nl + args + nl, verb: 'add' };
    const index = match.index + match[0].length;
    const tail = raw.slice(index);
    const following = /^[ \t]*\[/m.exec(tail);
    const end = following ? index + following.index : raw.length;
    const entry = raw.slice(index, end);
    let block = entry;
    for (const [key, replacement] of [['command', command], ['args', args], ['url', ''], ['bearer_token_env_var', '']]) {
      const line = new RegExp('^[ \\t]*' + key + '[ \\t]*=[ \\t]*(.*)$', 'm');
      const item = line.exec(block);
      if (item && key === 'args' && !/^\[.*\](?:\s*#.*)?\s*$/.test(item[1]))
        throw new Error('Codex desktop-control args uses unsupported multiline syntax');
      if (item) block = block.replace(line, () => replacement);
      else if (replacement) block = nl + replacement + block;
    }
    const content = raw.slice(0, index) + block + raw.slice(end);
    return { content, verb: content === raw ? 'already configured' : 'replace' };
  }

  const locations = [];
  if (values.config) {
    const path = resolve(values.config);
    const toml = /\.toml$/i.test(path);
    const openCode = /^opencode\.json$/i.test(basename(path));
    locations.push({ path, kind: toml ? 'Codex' : openCode ? 'OpenCode' : 'MCP',
      group: toml ? undefined : openCode ? 'mcp' : 'mcpServers', key: toml ? 'explicit.toml' : 'explicit.json' });
  }
  if (values.t3) for (const entry of await readdir(providers, { withFileTypes: true }).catch(error => {
    if (error.code === 'ENOENT') return [];
    throw error;
  })) {
    if (entry.isDirectory()) locations.push({ kind: 'Antigravity',
      path: join(providers, entry.name, 'config', 'mcp_config.json'), group: 'mcpServers', key: 'antigravity-' + entry.name + '.json' });
  }

  const apply = values.apply;
  const plan = [];
  let invalid = false;
  console.log(apply ? 'Apply' : 'Dry-run');
  for (const location of locations) {
    try {
      const raw = await readFile(location.path, 'utf8');
      const preamble = raw.startsWith('\uFEFF') ? '\uFEFF' : '';
      const { content, verb } = location.group ? jsonPatch(raw.slice(preamble.length).trim() ? raw.slice(preamble.length) : '{}' + String.fromCharCode(10), location.group, location.kind)
        : tomlPatch(raw.slice(preamble.length));
      console.log(location.kind + ' ' + location.path);
      console.log('  ' + verb + ' desktop-control -> node ' + pilot);
      if (verb !== 'already configured') {
        console.log('  backup -> ' + join(backup, location.key));
        plan.push({ ...location, original: raw, content: preamble + content });
      }
    } catch (error) {
      if (location.key.startsWith('explicit.') || error.code !== 'ENOENT') invalid = true;
      console.log(location.kind + ' ' + location.path + ' [' + (error.code === 'ENOENT' ? 'missing' : error.message) + ']');
    }
  }
  if (invalid) process.exitCode = 1;
  if (apply && invalid) throw new Error('Resolve invalid configuration before applying any changes');
  if (apply && plan.length) {
    await mkdir(backup, { recursive: true });
    for (const item of plan) {
      if (await readFile(item.path, 'utf8') !== item.original) throw new Error('Configuration changed during planning ' + item.path);
      await copyFile(item.path, join(backup, item.key));
    }
    const completed = [];
    try {
      for (const item of plan) {
        const temporary = join(item.path, '..', '.' + basename(item.path) + '.gui-pilot-' + process.pid);
        try {
          const mode = (await stat(item.path)).mode;
          await writeFile(temporary, item.content, { flag: 'wx', mode });
          if (await readFile(item.path, 'utf8') !== item.original) throw new Error('Configuration changed during migration ' + item.path);
          await rename(temporary, item.path);
          completed.push(item);
        } finally { await rm(temporary, { force: true }); }
      }
    } catch (error) {
      for (const item of completed.reverse()) {
        if (await readFile(item.path, 'utf8') === item.content) await copyFile(join(backup, item.key), item.path);
      }
      throw error;
    }
  }
}
