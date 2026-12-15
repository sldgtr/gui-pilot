import assert from 'node:assert/strict';
import { execFile, spawn } from 'node:child_process';
import { access, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { connect } from 'node:net';
import { join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { setTimeout as delay } from 'node:timers/promises';
import { healthy, hostRequest, main } from '../mcp/lib/host.mjs';

const run = promisify(execFile);
const scripts = fileURLToPath(new URL('.', import.meta.url));
const root = resolve(scripts, '..');
const installed = resolve(process.env.GUI_PILOT_HOME || process.env.GUI_PILOT_INSTALL_ROOT || join(process.env.LOCALAPPDATA, 'GuiPilot', 'app'));
const localData = join(process.env.LOCALAPPDATA, 'GuiPilot');
const scratch = await mkdtemp(join(localData, 'e2e-'));
const profile = join(scratch, 'edge-profile');
const sandboxToken = join(scratch, 'token');
const sandbox = { url: 'http://127.0.0.1:38421', tokenFile: sandboxToken, sharePath: scratch, guestSharePath: scratch };
const mcpConfig = join(scratch, 'config.json');
const noteTitle = 'GuiPilot-Test-' + process.pid + '.txt';
const noteFile = join(scratch, noteTitle);
const executable = join(installed, 'host', 'GuiPilot.Host.exe');
const mcpPath = join(installed, 'mcp', 'server.mjs');
const probe = join(scripts, 'e2e-probe.ps1');
const powershell = join(process.env.SystemRoot, 'System32', 'WindowsPowerShell', 'v1.0', 'powershell.exe');
const fixture = [];
const owned = new Set();
const beforeApp = new Map();
const results = [];
let client, cover, installedPid, note, calc, hasEdgeTest = false, sandboxChild;

function psArgs(mode, args = []) {
  return ['-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', probe, '-Mode', mode,
    '-InstallRoot', installed, ...args.map(String)];
}

async function native(mode, args) {
  const { stdout } = await run(powershell, psArgs(mode, args), { windowsHide: true, timeout: 15000 });
  return stdout.trim() ? JSON.parse(stdout) : undefined;
}

function appSpawn(file, args) {
  const process = spawn(file, args, { windowsHide: file !== powershell, stdio: ['ignore', 'ignore', 'pipe'] });
  fixture.push(process);
  process.stderr.on('data', piece => console.error('Fixture stderr', String(piece)));
  return new Promise((ok, fail) => {
    process.once('spawn', () => ok(process));
    process.once('error', fail);
  });
}

function connectMcp() {
  const server = spawn(process.execPath, [mcpPath], {
    env: { ...process.env, GUI_PILOT_CONFIG_FILE: mcpConfig }, windowsHide: true, stdio: ['pipe', 'pipe', 'pipe']
  });
  const calls = new Map();
  let id = 0;
  let diagnostics = '';
  server.stderr.setEncoding('utf8').on('data', piece => { diagnostics = (diagnostics + piece).slice(-4000); });
  createInterface({ input: server.stdout, crlfDelay: Infinity }).on('line', line => {
    const message = JSON.parse(line);
    const pending = calls.get(message.id);
    if (pending) pending.resolve(message);
  });
  server.on('exit', code => {
    for (const pending of calls.values()) pending.reject(new Error('MCP exited ' + code + ' ' + diagnostics));
  });
  const request = async (method, params) => {
    const key = ++id;
    let timer;
    try {
      const message = await new Promise((resolve, reject) => {
        calls.set(key, { resolve, reject });
        timer = setTimeout(() => reject(new Error('MCP request timed out ' + method + ' ' + JSON.stringify(params))), 150000);
        server.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: key, method, params }) + '\n');
      });
      if (message.error) throw new Error(JSON.stringify(message.error));
      return message.result;
    } finally { clearTimeout(timer); calls.delete(key); }
  };
  return {
    pid: server.pid, server, request,
    async call(name, args = {}, expectError) {
      const result = await request('tools/call', { name, arguments: args });
      const value = JSON.parse(result.content.find(item => item.type === 'text').text);
      if (expectError) {
        assert.equal(value.error, expectError, name + ' ' + JSON.stringify(value));
        assert.equal(result.isError, true);
      } else assert.ok(!result.isError, name + ' ' + JSON.stringify(value));
      return { ...value, image: result.content.find(item => item.type === 'image') };
    },
    async close() {
      if (server.exitCode !== null) return;
      const stopped = new Promise(resolve => server.once('exit', resolve));
      server.stdin.end();
      await stopped;
    }
  };
}

async function poll(action, limit = 12000, description = 'condition') {
  const until = Date.now() + limit;
  let last;
  do {
    try {
      const result = await action();
      if (result) return result;
    } catch (error) { last = error; }
    await delay(160);
  } while (Date.now() < until);
  throw last ?? new Error('Timed out waiting for ' + description);
}

async function step(id, name, run) {
  try {
    const detail = await run();
    results.push({ id, status: 'PASS', name, detail });
    console.log('PASS ' + id + ' ' + name + (detail ? ' ' + JSON.stringify(detail) : ''));
  } catch (error) {
    results.push({ id, status: 'FAIL', name, detail: error.message });
    console.error('FAIL ' + id + ' ' + name + '\n' + error.stack);
  }
}

function assertSameInput(before, after) {
  assert.deepEqual([after.x, after.y], [before.x, before.y], 'physical cursor position changed');
  assert.equal(after.foreground, before.foreground, 'foreground window changed');
  assert.equal(after.clipboard, before.clipboard, 'physical clipboard sequence changed');
}

async function requireForeground() {
  const current = await native('state');
  if (current.foreground !== cover.hwnd) {
    await poll(async () => {
      const prepared = await native('focus', ['-Value', cover.hwnd]);
      return prepared.focused;
    }, 5000, 'fixture window focus');
  }
  const state = await native('state');
  assert.equal(state.foreground, cover.hwnd, 'Control window should be in foreground');
  return state;
}

async function windows() { return (await client.call('gui_windows')).windows; }
const at = window => ({ hwnd: window.hwnd, ...(window === note ? { titleContains: noteTitle } : {}) });
const textOf = response => {
  const { text, value, name } = response.result;
  return (text ?? value ?? name ?? '').replace(/\r\n/g, '\n').replace(/[\r\n\u0000]+$/, '');
};

function pngDimensions(image) {
  assert.equal(image?.mimeType, 'image/png');
  const png = Buffer.from(image.data, 'base64');
  assert.equal(png.subarray(0, 8).toString('hex'), '89504e470d0a1a0a');
  const dimensions = [png.readUInt32BE(16), png.readUInt32BE(20)];
  assert.ok(Math.max(...dimensions) <= 1280, JSON.stringify(dimensions));
  return dimensions;
}

async function portInUse(port) {
  return new Promise(resolve => {
    const socket = connect({ host: '127.0.0.1', port });
    socket.once('connect', () => { socket.destroy(); resolve(true); });
    socket.once('error', () => { socket.destroy(); resolve(false); });
  });
}

try {
  await access(mcpPath);
  await writeFile(mcpConfig, JSON.stringify({ workstation: { remoteEndpoints: { sandbox } } }));
  await writeFile(noteFile, 'GuiPilot test file. Safe to edit.');
  assert.equal(await portInUse(38421), false, 'Sandbox test port 38421 is occupied');
  assert.equal(await portInUse(9333), false, 'Edge test port 9333 is occupied');
  await step(1, '计划任务冷启动、无控制台、MCP 关闭后宿主仍存活', async () => {
    await native('cold');
    await poll(async () => !await portInUse(38420), 10000, 'port 38420 closed');
    client = connectMcp();
    const init = await client.request('initialize', { protocolVersion: '2024-11-05', capabilities: {}, clientInfo: { name: 'e2e', version: '1' } });
    assert.equal(init.protocolVersion, '2024-11-05');
    const tools = (await client.request('tools/list')).tools;
    assert.equal(tools.length, 30);
    const status = await client.call('gui_status');
    assert.equal(status.hasConsole, false);
    assert.equal(status.testHooks, false);
    assert.equal(status.online, true);
    const mcpPid = client.pid;
    installedPid = status.pid;
    const proc = await native('parent', ['-ProcessId', status.pid]);
    assert.equal(proc.name, 'GuiPilot.Host.exe');
    assert.notEqual(proc.parent, mcpPid);
    assert.doesNotMatch(proc.parentName ?? '', /^node(\.exe)?$/i);
    assert.ok(proc.session >= 1);
    await client.close();
    assert.equal((await hostRequest(main, '/health')).pid, status.pid);
    client = connectMcp();
    assert.equal((await client.call('gui_status')).pid, status.pid);
    return { ...proc, mcpPid, hasConsole: status.hasConsole, ocrLanguages: status.ocrLanguages };
  });
  client ??= connectMcp();
  for (const names of ['notepad', 'CalculatorApp']) {
    beforeApp.set(names.toLowerCase(), new Set((await windows())
      .filter(window => window.processName.toLowerCase() === names.toLowerCase()).map(window => window.pid)));
  }
  const fixtureProcess = await appSpawn(powershell, psArgs('cover', ['-Value', String(process.pid)]));
  cover = await poll(async () => (await windows()).find(window => window.pid === fixtureProcess.pid &&
    window.title === 'GuiPilot E2E cover ' + process.pid), 12000, 'disposable foreground window');

  await step(2, '记事本中英文读写和 Ctrl+A，光标与前台保持', async () => {
    assert.equal(beforeApp.get('notepad').size, 0, 'a user Notepad instance is open; skip live typing to protect it');
    const before = await requireForeground();
    const launch = await client.call('gui_launch', { executable: 'notepad.exe', args: [noteFile], waitMs: 1000 });
    note = await poll(async () => (await windows()).find(window => window.processName.toLowerCase() === 'notepad' &&
      window.title.includes(noteTitle)), 12000, 'Notepad window with the disposable test file');
    owned.add(note.pid);
    const afterLaunch = await native('state');
    const foregroundAfterLaunch = (await windows()).find(item => item.hwnd === afterLaunch.foreground);
    console.log('NOTE_LAUNCH ' + JSON.stringify({ before: before.foreground, after: afterLaunch.foreground, hwnd: note.hwnd,
      foregroundProcess: foregroundAfterLaunch?.processName, hwndReturnedByLaunch: launch.hwnd }));
    const snapshot = await client.call('gui_snapshot', { target: at(note), includeImage: false });
    const edit = snapshot.elements.find(item => item.controlType === 'Document') ??
      snapshot.elements.find(item => item.controlType === 'Edit');
    assert.ok(edit, 'Notepad edit provider absent');
    const target = at(note);
    const wanted = 'T3 GUI Pilot 中文 Mixed English 123 🧪';
    const sent = await client.call('gui_type', { target, ref: edit.ref, text: wanted });
    const afterType = await native('state');
    const value = await poll(async () => {
      const response = await client.call('gui_read', { target, ref: edit.ref });
      assert.equal(textOf(response), wanted);
      return response;
    }, 4000, 'Notepad Unicode text');
    const selection = await client.call('gui_keys', { target, ref: edit.ref, keys: 'ctrl+a' });
    const verified = await client.call('gui_read', { target, ref: edit.ref });
    assert.equal(textOf(verified), wanted);
    assert.equal(verified.result.textSelection?.[0]?.trimEnd(), wanted, 'Ctrl+A should select the test text');
    const afterKeys = await native('state');
    console.log('NOTE_ACTIONS ' + JSON.stringify({ launch: afterLaunch, type: afterType, keys: afterKeys }));
    assertSameInput(before, afterLaunch);
    assertSameInput(before, afterType);
    assertSameInput(before, afterKeys);
    return { hwnd: note.hwnd, type: sent.method, keys: selection.method, text: textOf(value), foreground: before.foreground, cursor: [before.x, before.y] };
  });

  await step(3, 'UWP 计算器 1+2=3，光标与前台保持', async () => {
    assert.equal(beforeApp.get('calculatorapp').size, 0, 'a user Calculator instance is open');
    const packageState = await native('calculator');
    assert.ok(packageState.installed, 'Microsoft.WindowsCalculator UWP package is absent for the current user');
    const before = await requireForeground();
    const launched = await client.call('gui_launch', { executable: 'calc.exe', waitMs: 9000, timeoutMs: 12000 });
    calc = launched.window ?? await poll(async () => (await windows()).find(window => /CalculatorApp/i.test(window.processName)));
    owned.add(calc.pid);
    const target = at(calc);
    const choices = ['num1Button', 'plusButton', 'num2Button', 'equalButton'];
    const methods = [];
    for (const id of choices) {
      const view = await client.call('gui_snapshot', { target, includeImage: false });
      const element = view.elements.find(item => item.automationId.toLowerCase() === id.toLowerCase());
      assert.ok(element, id + ' unavailable ' + JSON.stringify(view.elements.map(item => [item.name, item.automationId])));
      methods.push((await client.call('gui_click', { target, ref: element.ref })).method);
    }
    const read = await poll(async () => {
      const response = await client.call('gui_read', { target, selector: { automationId: 'CalculatorResults' } });
      assert.match(response.result.name + ' ' + textOf(response), /(?:^|[^\d])3(?:[^\d]|$)/);
      return response.result.name;
    }, 4000, 'Calculator result');
    assertSameInput(before, await native('state'));
    return { result: read, methods, process: calc.processName };
  });

  await step(4, '被遮挡窗口可后台截取，SoM 标签数量一致', async () => {
    assert.ok(note, 'Notepad window unavailable');
    await requireForeground();
    await client.call('gui_window', { target: at(note), action: 'move', x: cover.rect.x + 35, y: cover.rect.y + 35 });
    await client.call('gui_window', { target: at(note), action: 'resize', width: 710, height: 460 });
    await client.call('gui_window', { target: at(cover), action: 'topmost' });
    await client.call('gui_window', { target: at(note), action: 'bottom' });
    const state = await native('state', ['-Value', note.hwnd, '-ProcessId', cover.hwnd]);
    assert.equal(state.above, true, 'disposable cover is in front of Notepad in z-order ' + JSON.stringify(state));
    const original = (await client.call('gui_windows', { target: at(note) })).windows[0].rect;
    assert.ok(original.x >= cover.rect.x && original.y >= cover.rect.y &&
      original.x + original.width <= cover.rect.x + cover.rect.width &&
      original.y + original.height <= cover.rect.y + cover.rect.height, 'Notepad is fully covered');
    const raw = await client.call('gui_screenshot', { target: at(note) });
    pngDimensions(raw.image);
    const rawStats = await native('image', ['-Value', raw.path]);
    assert.ok(rawStats.positive > 25 && rawStats.colors > 5, 'raw background capture content is blank');
    const view = await client.call('gui_snapshot', { target: at(note) });
    pngDimensions(view.image);
    assert.match(view.path, /_som\.png$/i);
    assert.ok(view.markCount > 0);
    assert.equal(view.markCount, view.elements.length);
    assert.equal(new Set(view.elements.map(item => item.ref)).size, view.markCount);
    for (const [index, element] of view.elements.entries()) assert.equal(element.ref, 'e' + (index + 1));
    const marks = await native('image', ['-Value', view.path]);
    assert.ok(marks.red > 5, 'no red marks detected');
    const hiddenImage = await client.call('gui_screenshot', { target: at(note), includeImage: false });
    assert.equal(hiddenImage.image, undefined);
    await access(hiddenImage.path);
    await client.call('gui_window', { target: at(note), action: 'minimize' });
    await poll(async () => (await client.call('gui_windows', { target: at(note) })).windows[0].minimized);
    const minimizedInput = await native('state');
    const restored = await client.call('gui_screenshot', { target: at(note), includeImage: false });
    assert.equal(restored.restoredFromMinimized, true);
    const restoredInput = await native('state');
    console.log('NOTE_RESTORE ' + JSON.stringify({ before: state, minimized: minimizedInput, restored: restoredInput }));
    assertSameInput(state, minimizedInput);
    assertSameInput(state, restoredInput);
    return { method: raw.method, rawStats, marks: view.markCount, overlay: view.path, restored: true };
  });

  await step(5, '记事本 OCR 文本查找', async () => {
    assert.ok(note, 'Notepad window unavailable');
    const target = at(note);
    const status = await client.call('gui_status');
    assert.ok(status.ocrLanguages.length > 0);
    const english = 'PILOT SCREEN READER SAMPLE';
    await client.call('gui_type', { target, text: english });
    const response = await poll(async () => {
      const found = await client.call('gui_find', { target, text: 'READER', ocrOnly: true, language: 'en-US' });
      return found.ocr.length ? found : null;
    }, 7000, 'English OCR hit');
    let chinese;
    if (status.ocrLanguages.includes('zh-Hans-CN')) {
      await client.call('gui_type', { target, text: '中文光学识别测试' });
      chinese = await poll(async () => {
        const found = await client.call('gui_find', { target, text: '中文', ocrOnly: true, language: 'zh-Hans-CN' });
        if (found.ocr.length) return found.ocr[0].text;
        const recognized = await client.call('gui_read', { target, ocr: true, language: 'zh-Hans-CN' });
        throw new Error('Chinese OCR result ' + JSON.stringify(recognized.ocr.map(line => line.text).filter(text => /识别|学|测试|中文|中 文/.test(text))));
      }, 7000, 'Chinese OCR hit');
    }
    return { languages: status.ocrLanguages, hit: response.ocr[0].text, chinese };
  });

  await step(6, 'Edge CDP 后台 DOM 点击、输入、求值、导航、截图', async () => {
    const before = await requireForeground();
    const edge = join(process.env['ProgramFiles(x86)'], 'Microsoft', 'Edge', 'Application', 'msedge.exe');
    const document = 'data:text/html;charset=utf-8,' + encodeURIComponent('<title>Pilot E2E</title><button id="button" onclick="document.querySelector(\'#state\').innerText=\'clicked\'">Click</button><input id="edit" placeholder="Text"><p id="state">idle</p>');
    hasEdgeTest = true;
    await appSpawn(edge, ['--headless=new', '--remote-debugging-port=9333', '--user-data-dir=' + profile,
      '--no-first-run', '--no-default-browser-check', '--window-size=1000,750', document]);
    const page = await poll(async () => (await client.call('cdp_targets', { port: 9333 })).targets.find(target => target.title === 'Pilot E2E'));
    const cdp = { port: 9333, targetId: page.id };
    const snapshot = await client.call('cdp_snapshot', cdp);
    assert.ok(snapshot.elements.some(item => item.selector === '#edit'));
    await client.call('cdp_act', { ...cdp, action: 'click', ref: snapshot.elements.find(item => item.selector === '#button').ref });
    await client.call('cdp_act', { ...cdp, action: 'type', ref: snapshot.elements.find(item => item.selector === '#edit').ref, text: 'CDP 中文' });
    const result = await client.call('cdp_act', { ...cdp, action: 'eval', expression: '[document.querySelector("#state").textContent, document.querySelector("#edit").value]' });
    assert.deepEqual(result.value, ['clicked', 'CDP 中文']);
    const shot = await client.call('cdp_act', { ...cdp, action: 'screenshot' });
    const dimensions = pngDimensions(shot.image);
    await access(shot.path);
    await client.call('cdp_act', { ...cdp, action: 'navigate', url: 'data:text/html,<title>Pilot%20navigated</title><button>OK</button>' });
    await poll(async () => (await client.call('cdp_snapshot', cdp)).title === 'Pilot navigated');
    await client.call('cdp_act', { ...cdp, action: 'click', ref: 'e99' }, 'stale_ref');
    assertSameInput(before, await native('state'));
    return { title: page.title, result: result.value, dimensions, screenshot: shot.path };
  });

  async function guest() {
    if (sandboxChild) return;
    await writeFile(sandboxToken, 'f'.repeat(64) + '\n');
    sandboxChild = await appSpawn(executable, ['--mode', 'sandbox', '--bind', '127.0.0.1', '--port', '38421',
      '--token-file', sandboxToken, '--announce', join(scratch, 'endpoint.json'), '--test-hooks']);
    await poll(() => healthy(sandbox), 10000, 'loopback sandbox test host');
  }

  await step(7, '测试急停拒绝动作，只读保留，生产无暂停接口与恢复 API', async () => {
    await guest();
    await assert.rejects(() => hostRequest(main, '/test/pause', {}), { code: 'http_404' });
    await assert.rejects(() => hostRequest(main, '/exec', {}), { code: 'http_404' });
    const paused = await hostRequest(sandbox, '/test/pause', {});
    assert.equal(paused.paused, true);
    const status = await client.call('gui_status', { workstation: 'sandbox' });
    assert.equal(status.paused, true);
    await client.call('gui_type', { target: { workstation: 'sandbox', hwnd: cover.hwnd }, text: 'must never send' }, 'paused_by_user');
    await client.call('workstation_exec', { executable: 'cmd.exe', args: ['/c', 'exit', '42'] }, 'paused_by_user');
    assert.ok((await client.call('gui_windows', { workstation: 'sandbox' })).windows.length > 0);
    await assert.rejects(() => hostRequest(sandbox, '/test/resume', {}), { code: 'http_404' });
    await assert.rejects(() => hostRequest(sandbox, '/resume', {}), { code: 'http_404' });
    assert.equal((await client.call('gui_status', { workstation: 'sandbox' })).paused, true);
    return { status: 'paused_by_user', productionTestHooks: false, resumeRoutes: '404' };
  });

  await step(8, 'Windows Sandbox 状态、WSB 配置、38421 MCP 工位路由和沙盒命令', async () => {
    await guest();
    const workstation = await client.call('workstation_status');
    assert.equal(workstation.status, workstation.installed ? 'running' : 'not_installed');
    assert.equal(workstation.remoteOnline, true);
    if (!workstation.installed) assert.match(workstation.hint, /Enable-Workstation/);
    await run(process.execPath, ['--test', join(scripts, 'workstation.test.mjs')], { windowsHide: true });
    const snapshot = await client.call('gui_snapshot', { target: { workstation: 'sandbox', hwnd: cover.hwnd } });
    assert.equal(snapshot.window.hwnd, cover.hwnd);
    pngDimensions(snapshot.image);
    assert.ok(snapshot.path.toLowerCase().startsWith(scratch.toLowerCase() + '\\shots\\'));
    await access(snapshot.path);
    const exited = new Promise(resolve => sandboxChild.once('exit', resolve));
    sandboxChild.kill();
    await exited;
    sandboxChild = undefined;
    await guest();
    const result = await client.call('workstation_exec', { executable: 'cmd.exe', args: ['/d', '/c', 'echo PILOT_SANDBOX_OK'] });
    assert.equal(result.exitCode, 0);
    assert.equal(result.stdout.trim(), 'PILOT_SANDBOX_OK');
    return { workstation, routedHostPid: sandboxChild.pid, captureMethod: snapshot.method, exec: result.stdout.trim() };
  });

  await step(9, 'dotnet test 与全部 .mjs 语法检查', async () => {
    const { stdout } = await run('dotnet', ['test', join(root, 'host', 'GuiPilot.Tests'), '--nologo'], { cwd: root, windowsHide: true });
    const { readdir } = await import('node:fs/promises');
    const paths = (await Promise.all(['mcp', 'scripts'].map(async folder => (await readdir(join(root, folder), { recursive: true }))
      .filter(file => file.endsWith('.mjs')).map(file => join(root, folder, file))))).flat();
    for (const path of paths) await run(process.execPath, ['--check', path], { windowsHide: true });
    return { tests: stdout.split(/\r?\n/).find(line => /Passed!/.test(line))?.trim(), checked: paths.length };
  });

  await step(10, '旧桌面工具名兼容', async () => {
    const list = await client.call('desktop_list_windows', { query: 'GuiPilot E2E cover' });
    assert.ok(list.windows.some(window => window.hwnd === cover.hwnd && window.bounds.width > 0));
    const shot = await client.call('desktop_screenshot', { hwnd: cover.hwnd });
    pngDimensions(shot.image);
    await access(shot.path);
    await client.call('gui_window', { target: at(cover), action: 'close' });
    await poll(async () => !(await windows()).some(item => item.hwnd === cover.hwnd), 5000, 'fixture closed');
    return { windows: list.windows.length, shot: shot.path };
  });
} finally {
  if (hasEdgeTest) {
    try { await native('cleanup', ['-Value', profile]); }
    catch (error) { console.error('Edge cleanup', error.message); process.exitCode = 1; }
  }

  if (note && client) {
    try {
      // Restore the test buffer to its original contents before cleaning up the process created for this run.
      await client.call('gui_type', { target: at(note), text: 'GuiPilot test file. Safe to edit.' });
    } catch (error) { console.error('Notepad cleanup', error.message); process.exitCode = 1; }
  }
  for (const pid of owned) {
    try { process.kill(pid); }
    catch (error) { if (error.code !== 'ESRCH') { console.error('Test app cleanup', pid, error.message); process.exitCode = 1; } }
  }
  await Promise.all(fixture.map(async child => {
    if (child.exitCode !== null || child.signalCode !== null) return;
    const finished = new Promise(resolve => child.once('exit', resolve));
    child.kill();
    await finished;
  }));
  await client?.close();
  await rm(scratch, { recursive: true, force: true, maxRetries: 5, retryDelay: 250 });
  const health = await hostRequest(main, '/health');
  assert.ok(health.ok && health.pid === installedPid, 'official host survives MCP and fixture cleanup');
  assert.equal(await portInUse(38421), false, 'test Sandbox port still occupied');
  assert.equal(await portInUse(9333), false, 'test Edge port still occupied');
  console.log('CLEANUP ' + JSON.stringify({ stoppedAppPids: [...owned], officialHost: health.pid, testPortsClosed: [38421, 9333] }));
}
const failed = results.filter(result => result.status === 'FAIL');
console.log('RESULT ' + JSON.stringify({ passed: results.length - failed.length, total: results.length, failed }));
if (failed.length || results.length !== 10) process.exitCode = 1;
