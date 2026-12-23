import { randomBytes } from 'node:crypto';
import { spawn } from 'node:child_process';
import { access, mkdir, readFile, rename, rm, writeFile } from 'node:fs/promises';
import { basename, isAbsolute, join, normalize, relative, resolve, win32 } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { audit, data, execute, healthy, hostRequest, PilotError, root, timeoutFor } from './host.mjs';

const share = join(data, 'workstation', 'share');
const work = join(data, 'workstation');
const announcement = join(share, 'endpoint.json');
const ownership = join(work, 'instance.json');
const tokenFile = join(share, 'token');
const sandboxExe = join(process.env.SystemRoot ?? 'C:\\Windows', 'System32', 'WindowsSandbox.exe');
const apps = join(data, 'apps');
let transition;

async function exists(path) { try { await access(path); return true; } catch { return false; } }
async function json(path) {
  try { return JSON.parse(await readFile(path, 'utf8')); }
  catch (error) { if (error.code === 'ENOENT') return undefined; throw error; }
}

function xml(value) {
  return String(value).replace(/[&<>"']/g, character => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&apos;' })[character]);
}

export function buildWsb({ installRoot = root, sharePath = share, appsPath, mappings = [] } = {}) {
  const directories = [
    { host: installRoot, guest: 'C:\\GuiPilot', readOnly: true },
    { host: sharePath, guest: 'C:\\Share', readOnly: false }
  ];
  if (appsPath) directories.push({ host: appsPath, guest: 'C:\\Apps', readOnly: true });
  for (const entry of mappings) directories.push({ ...entry, readOnly: entry.readOnly !== false });
  const guests = [];
  const mapped = directories.map(({ host, guest, readOnly }) => {
    if (typeof host !== 'string' || typeof guest !== 'string' ||
        !win32.isAbsolute(host) || !/^[a-z]:\\[^\\]/i.test(guest) || host.includes('\0') || guest.includes('\0')) {
      throw new PilotError('invalid_workspace_mapping');
    }
    const name = win32.normalize(guest).replace(/\\$/, '').toLowerCase();
    if (/^[a-z]:$/i.test(name) || guests.some(value => value === name || value.startsWith(name + '\\') || name.startsWith(value + '\\')))
      throw new PilotError('overlapping_workspace_mapping', guest);
    guests.push(name);
    return '    <MappedFolder><HostFolder>' + xml(host) + '</HostFolder><SandboxFolder>' + xml(guest) +
      '</SandboxFolder><ReadOnly>' + readOnly + '</ReadOnly></MappedFolder>';
  });
  return [
    '<Configuration>', '  <VGpu>Enable</VGpu>', '  <Networking>Enable</Networking>',
    '  <ClipboardRedirection>Disable</ClipboardRedirection>', '  <AudioInput>Disable</AudioInput>',
    '  <VideoInput>Disable</VideoInput>', '  <MappedFolders>', ...mapped, '  </MappedFolders>',
    '  <LogonCommand><Command>C:\\Windows\\System32\\cmd.exe /d /c C:\\Share\\start-host.cmd</Command></LogonCommand>',
    '</Configuration>', ''
  ].join('\r\n');
}

export const guestBootstrap = [
  '@echo off',
  'netsh advfirewall firewall add rule name="GUI Pilot Guest" dir=in action=allow protocol=TCP localport=38420 >nul',
  'start "" "C:\\GuiPilot\\host\\GuiPilot.Host.exe" --mode sandbox --bind 0.0.0.0 --port 38420 --token-file "C:\\Share\\token" --announce "C:\\Share\\endpoint.json"',
  ''
].join('\r\n');

export async function sandboxEndpoint(settings) {
  const override = settings.workstation?.remoteEndpoints?.sandbox;
  if (override) {
    if (!override.url || typeof override.tokenFile !== 'string' || !isAbsolute(override.tokenFile))
      throw new PilotError('invalid_remote_endpoint', 'Sandbox requires a URL and an absolute tokenFile path.');
    return { ...override, sharePath: override.sharePath, guestSharePath: override.guestSharePath };
  }
  const state = await json(announcement);
  if (!state) throw new PilotError('workstation_offline', 'Workstation is offline.');
  return { url: state.url, tokenFile, sharePath: share, guestSharePath: 'C:\\Share' };
}

export function translateShot(endpoint, value) {
  if (!value || !endpoint?.sharePath || !endpoint?.guestSharePath) return value;
  const tail = win32.relative(endpoint.guestSharePath, value);
  if (!tail || tail === '..' || tail.startsWith('..\\') || win32.isAbsolute(tail))
    throw new PilotError('invalid_remote_shot');
  return resolve(endpoint.sharePath, ...tail.split('\\'));
}

let featureProbe;
let featureCheckedAt = 0;
function sandboxFeatureState() {
  if (featureProbe && Date.now() - featureCheckedAt < 5000) return featureProbe;
  featureCheckedAt = Date.now();
  const query = `(Get-CimInstance Win32_OptionalFeature -Filter "Name='Containers-DisposableClientVM'").InstallState`;
  featureProbe = execute('powershell.exe', ['-NoProfile', '-NonInteractive', '-EncodedCommand',
    Buffer.from(query, 'utf16le').toString('base64')], { windowsHide: true, timeout: 2500 })
    .then(({ stdout }) => ({ 1: 'enabled', 2: 'disabled', 3: 'absent' })[stdout.trim()] ?? 'unknown',
      () => 'unknown');
  return featureProbe;
}

export async function workstationStatus(settings) {
  const [hasExecutable, featureState] = await Promise.all([exists(sandboxExe), sandboxFeatureState()]);
  const installed = hasExecutable && !['disabled', 'absent'].includes(featureState);
  let remote;
  try { remote = await healthy(await sandboxEndpoint(settings)); } catch { remote = false; }
  return {
    status: installed ? (remote ? 'running' : 'stopped') : 'not_installed',
    installed, featureState, available: installed, remoteOnline: remote, override: !!settings.workstation?.remoteEndpoints?.sandbox,
    hint: installed ? undefined : 'Enable Windows Sandbox as administrator and reboot if prompted.'
  };
}

async function verifiedProcess(record) {
  if (!record?.pid || !Number.isInteger(record.pid) || !record.file) return false;
  const script = '$p=Get-CimInstance Win32_Process -Filter "ProcessId=' + record.pid +
    '"; if($p){$p | Select-Object Name,CommandLine | ConvertTo-Json -Compress}';
  const { stdout } = await execute('powershell.exe', ['-NoProfile', '-NonInteractive', '-EncodedCommand',
    Buffer.from(script, 'utf16le').toString('base64')], { windowsHide: true, timeout: 5000 });
  if (!stdout.trim()) return false;
  const process = JSON.parse(stdout);
  return process.Name?.toLowerCase() === basename(sandboxExe).toLowerCase() &&
    process.CommandLine?.toLowerCase().includes(record.file.toLowerCase());
}

function serialize(run) {
  if (transition) throw new PilotError('workstation_busy');
  transition = run().finally(() => { transition = undefined; });
  return transition;
}

export function startWorkstation(settings, endpoint, args) {
  return serialize(async () => {
    const status = await workstationStatus(settings);
    if (status.override) {
      if (!status.remoteOnline) throw new PilotError('workstation_offline');
      return { status: 'running', source: 'remote_override' };
    }
    if (!status.installed) throw new PilotError('not_installed', status.hint);
    if (status.remoteOnline) return { status: 'running', source: 'sandbox' };

    await mkdir(share, { recursive: true });
    const prior = await json(ownership);
    if (await verifiedProcess(prior)) throw new PilotError('workstation_busy', 'Previous workstation still running.');
    const mappings = args.mappings ?? [];
    for (const mapping of mappings) {
      if (typeof mapping.host !== 'string' || !await exists(mapping.host))
        throw new PilotError('workspace_mapping_missing', String(mapping.host));
    }
    const wsb = buildWsb({ appsPath: await exists(apps) ? apps : undefined, mappings });
    const file = join(work, 'GuiPilot.wsb');
    await rm(announcement, { force: true });
    await writeFile(tokenFile + '.tmp', randomBytes(32).toString('hex') + '\n');
    await rename(tokenFile + '.tmp', tokenFile);
    await writeFile(join(share, 'start-host.cmd'), guestBootstrap);
    await writeFile(file, wsb);
    await hostRequest(endpoint, '/guard', {});
    const child = spawn(sandboxExe, [file], { windowsHide: true, detached: true, stdio: 'ignore' });
    await new Promise((ready, fail) => { child.once('spawn', ready); child.once('error', fail); });
    child.unref();
    const record = { pid: child.pid, file };
    await writeFile(ownership, JSON.stringify(record));
    try {
      const stop = Date.now() + 120000;
      while (Date.now() < stop) {
        await hostRequest(endpoint, '/guard', {});
        const state = await json(announcement);
        if (state && await healthy(await sandboxEndpoint(settings))) {
          const visible = await hostRequest(endpoint, '/api/gui_windows', { target: { processName: 'WindowsSandbox' } });
          const window = visible.windows?.find(item => item.pid === child.pid);
          if (window) await hostRequest(endpoint, '/api/gui_window', { target: { hwnd: window.hwnd }, action: 'bottom' });
          return { status: 'running', source: 'sandbox' };
        }
        await delay(600);
      }
      throw new PilotError('workstation_timeout', 'No workstation endpoint within 120 seconds.');
    } catch (error) {
      if (await verifiedProcess(record).catch(() => false)) child.kill();
      throw error;
    }
  });
}

export function stopWorkstation(settings, endpoint) {
  return serialize(async () => {
    if (settings.workstation?.remoteEndpoints?.sandbox) throw new PilotError('external_workstation', 'External endpoints are managed by their owner.');
    const record = await json(ownership);
    await hostRequest(endpoint, '/guard', {});
    if (await verifiedProcess(record)) {
      await execute('taskkill.exe', ['/PID', String(record.pid), '/T'], { windowsHide: true, timeout: 5000 });
    }
    await Promise.all([rm(announcement, { force: true }), rm(ownership, { force: true })]);
    return { status: 'stopped' };
  });
}

export async function workstationAction(name, settings, endpoint, args) {
  const start = Date.now();
  let outcome = 'ok';
  try {
    await hostRequest(endpoint, '/guard', {});
    if (name === 'workstation_start') return await startWorkstation(settings, endpoint, args);
    if (name === 'workstation_stop') return await stopWorkstation(settings, endpoint);
    return await hostRequest(await sandboxEndpoint(settings), '/exec', args, timeoutFor(args));
  } catch (error) {
    outcome = error.code ?? 'workstation_error';
    throw error;
  } finally {
    await audit(endpoint, { tool: name, method: 'workstation', result: outcome, elapsedMs: Date.now() - start });
  }
}
