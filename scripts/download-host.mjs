import { createHash, randomUUID } from 'node:crypto';
import { createWriteStream, existsSync } from 'node:fs';
import { mkdir, link, unlink } from 'node:fs/promises';
import { dirname } from 'node:path';
import { fileURLToPath } from 'node:url';
import { pipeline } from 'node:stream/promises';
import { execFileSync } from 'node:child_process';

const release = 'https://github.com/sldgtr/gui-pilot/releases/download/';
const pinned = release + 'v1.3.1/';
const latest = 'https://api.github.com/repos/sldgtr/gui-pilot/releases/latest';
const asset = 'GuiPilot.Host.exe';
const origins = new Set(['https://github.com', 'https://api.github.com',
  'https://release-assets.githubusercontent.com', 'https://objects.githubusercontent.com']);

async function get(url, request) {
  for (let i = 0; i < 6; i++) {
    const target = new URL(url);
    if (!origins.has(target.origin) || target.username || target.password)
      throw Error('Untrusted release redirect');
    const response = await request(target, { redirect: 'manual', signal: AbortSignal.timeout(180000) });
    if (response.status === 200) return response;
    await response.body?.cancel();
    if (response.status === 404) return null;
    const location = response.headers.get('location');
    if (!location || ![301,302,303,307,308].includes(response.status))
      throw Error('GitHub download failed: HTTP ' + response.status);
    url = new URL(location, target);
  }
  throw Error('Too many release redirects');
}

export async function download(destination, request = fetch) {
  let base = pinned;
  let response = await get(base + asset, request);
  if (!response) {
    const tag = (await (await get(latest, request))?.json())?.tag_name;
    if (!/^v?\d+\.\d+\.\d+$/.test(tag)) throw Error('No compatible stable release found');
    base = release + tag + '/';
    console.warn('Pinned asset unavailable. Using', base + asset);
    response = await get(base + asset, request);
  }
  if (!response?.body) throw Error('Missing release asset');
  const temp = destination + '.' + randomUUID() + '.tmp';
  try {
    const sums = await get(base + 'SHA256SUMS.txt', request);
    const expected = sums && /^([0-9a-f]{64})[ \t]+\*?GuiPilot\.Host\.exe[ \t]*\r?$/im.exec(await sums.text())?.[1];
    if (sums && !expected) throw Error('Missing host checksum in SHA256SUMS.txt');
    if (!sums) console.warn('No SHA256SUMS.txt for this release. Relying on GitHub HTTPS.');
    await mkdir(dirname(destination), { recursive: true });
    const hash = createHash('sha256');
    let prefix = '';
    await pipeline(response.body, async function* (chunks) {
      for await (const chunk of chunks) {
        if (prefix.length < 2) prefix += Buffer.from(chunk.subarray(0, 2 - prefix.length)).toString('latin1');
        hash.update(chunk);
        yield chunk;
      }
    }, createWriteStream(temp, { flags: 'wx' }));
    if (prefix !== 'MZ') throw Error('Invalid Windows executable');
    if (expected && hash.digest('hex') !== expected.toLowerCase()) throw Error('Host SHA256 mismatch');
    await link(temp, destination); // Atomic and refuses an existing destination.
  } finally {
    if (!response.body.locked) await response.body.cancel().catch(() => {});
    await unlink(temp).catch(error => { if (error.code !== 'ENOENT') throw error; });
  }
}

export async function install(destination, apply) {
  if (existsSync(destination)) return console.log('Existing host preserved:', destination);
  console.log('Download', pinned + asset, '→', destination,
    '\nFallback on 404:', latest, '\nRegister GUI Pilot Host for the current interactive user (Limited).');
  if (!apply) return;
  if (process.platform !== 'win32') throw Error('Host installation requires Windows');
  await download(destination);
  try {
    execFileSync('powershell.exe', ['-NoProfile','-NonInteractive','-File',
      fileURLToPath(new URL('./Register-Host.ps1', import.meta.url)), '-HostExecutable', destination,
      '-NoReplace', '-Start'], { windowsHide: true, stdio: 'inherit' });
  } catch {
    throw Error('Host saved at ' + destination + '. Check the existing task and PowerShell policy before registering manually.');
  }
}
