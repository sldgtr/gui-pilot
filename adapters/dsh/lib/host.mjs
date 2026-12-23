import { existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { homedir } from 'node:os';
import { execFile, spawn } from 'node:child_process';
import { readFile, mkdir } from 'node:fs/promises';
import { dirname, join, resolve } from 'node:path';
import { promisify } from 'node:util';
import { setTimeout as delay } from 'node:timers/promises';

export const execute = promisify(execFile);
export const data = join(process.env.LOCALAPPDATA ?? join(homedir(), 'AppData', 'Local'), 'GuiPilot');
const adjacent = fileURLToPath(new URL('../../', import.meta.url));
export const root = process.env.GUI_PILOT_HOME || process.env.GUI_PILOT_INSTALL_ROOT ||
  (existsSync(join(adjacent, 'host', 'GuiPilot.Host.exe')) ? adjacent : join(data, 'app'));
export const taskName = 'GUI Pilot Host';
export const hostExe = join(root, 'host', 'GuiPilot.Host.exe');
export const tokenFile = join(data, 'token');
export const main = { url: 'http://127.0.0.1:38420', tokenFile };
const configFile = process.env.GUI_PILOT_CONFIG_FILE ?? join(data, 'config.json');

export class PilotError extends Error {
  constructor(code, message = code) {
    super(message);
    this.code = code;
  }
}

export async function config() {
  try { return JSON.parse((await readFile(configFile, 'utf8')).replace(/^\uFEFF/, '')); }
  catch (error) {
    if (error.code === 'ENOENT') return {};
    throw new PilotError('invalid_config', configFile + ' ' + error.message);
  }
}

export async function hostRequest(endpoint, path, args, timeout = 12000) {
  const token = endpoint.token ?? (await readFile(endpoint.tokenFile, 'utf8')).trim();
  const url = new URL(path, endpoint.url);
  if (!['http:', 'https:'].includes(url.protocol) || url.username || url.password) {
    throw new PilotError('invalid_endpoint');
  }
  const caller = (process.env.GUI_PILOT_CALLER ?? '').replace(/[^\x20-\x7e]|[\[\]]/g, '').trim().slice(0, 40);
  const response = await fetch(url, {
    method: args === undefined ? 'GET' : 'POST',
    headers: { Authorization: 'Bearer ' + token, 'Content-Type': 'application/json',
      ...(caller ? { 'X-GuiPilot-Caller': caller } : {}) },
    body: args === undefined ? undefined : JSON.stringify(args),
    redirect: 'error',
    signal: AbortSignal.timeout(timeout)
  });
  const result = await response.json().catch(() => ({}));
  if (!response.ok) {
    const error = new PilotError(result.error ?? 'http_' + response.status, result.message ?? result.error);
    if (error.code === 'user_yielding' && Number.isInteger(result.yieldRemainingMs))
      error.yieldRemainingMs = result.yieldRemainingMs;
    throw error;
  }
  return result;
}

export async function healthy(endpoint) {
  try { return (await hostRequest(endpoint, '/health', undefined, 300)).host === 'gui-pilot'; }
  catch { return false; }
}

function shellLiteral(value) {
  return "'" + value.replaceAll("'", "''") + "'";
}

async function register() {
  const exe = shellLiteral(hostExe);
  const folder = shellLiteral(dirname(hostExe));
  const script = [
    '$ErrorActionPreference="Stop"',
    '$user=[Security.Principal.WindowsIdentity]::GetCurrent().Name',
    '$action=New-ScheduledTaskAction -Execute ' + exe + ' -WorkingDirectory ' + folder,
    '$principal=New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited',
    '$trigger=New-ScheduledTaskTrigger -AtLogOn -User $user',
    '$settings=New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries',
    'Register-ScheduledTask -TaskName ' + shellLiteral(taskName) +
      ' -Action $action -Principal $principal -Trigger $trigger -Settings $settings | Out-Null'
  ].join('\n');
  await execute('powershell.exe', ['-NoProfile', '-NonInteractive', '-EncodedCommand',
    Buffer.from(script, 'utf16le').toString('base64')], { windowsHide: true, timeout: 4500 });
}

let activation;
export async function ensureHost() {
  if (await healthy(main)) return main;
  activation ??= start().finally(() => { activation = undefined; });
  return activation;
}

async function start() {
  const deadline = Date.now() + 15000;
  const run = () => execute('schtasks.exe', ['/Run', '/TN', taskName], { windowsHide: true, timeout: 2500 });
  let scheduled = false;
  try { await run(); scheduled = true; }
  catch {
    if (!existsSync(hostExe)) throw new PilotError('host_unavailable', hostExe);
    try { await register(); await run(); scheduled = true; }
    catch { /* Explorer can launch the GUI executable in the interactive shell. */ }
  }

  const fallback = () => {
    if (!existsSync(hostExe)) return;
    const launcher = spawn('explorer.exe', [hostExe], { windowsHide: true, stdio: 'ignore' });
    launcher.on('error', () => {});
    launcher.unref();
  };
  if (!scheduled) fallback();
  const fallbackAt = Date.now() + 4000;
  while (Date.now() < deadline) {
    if (await healthy(main)) return main;
    if (scheduled && Date.now() >= fallbackAt) {
      scheduled = false;
      fallback();
    }
    await delay(220);
  }
  throw new PilotError('host_unavailable', 'GUI Pilot unavailable after 15 seconds. Host: ' + hostExe +
    '. Logs: ' + join(data, 'logs'));
}

export function timeoutFor(args, fallback = 10000) {
  return Math.max(100, Math.min(60000, Number.isInteger(args.timeoutMs) ? args.timeoutMs : fallback)) + 3000;
}

export async function audit(endpoint, note) {
  await hostRequest(endpoint, '/audit', note, 1500).catch(() => {});
}

export async function shotsFolder() {
  const path = resolve(data, 'shots');
  await mkdir(path, { recursive: true });
  return path;
}
