import { createInterface } from 'node:readline';
import { copyFile } from 'node:fs/promises';
import { isAbsolute } from 'node:path';
import { audit, config, ensureHost, hostRequest, PilotError, timeoutFor } from './lib/host.mjs';
import { cdp } from './lib/cdp.mjs';
import { sandboxEndpoint, translateShot, workstationAction, workstationStatus } from './lib/workstation.mjs';
import { aliases, legacy, tools } from './lib/tools.mjs';

const names = new Set(tools.map(tool => tool.name));
const mutating = new Set(['gui_click', 'gui_type', 'gui_keys', 'gui_scroll', 'gui_drag', 'gui_hover', 'gui_launch', 'gui_window']);
const transport = createInterface({ input: process.stdin, crlfDelay: Infinity });
const output = value => process.stdout.write(JSON.stringify(value) + '\n');

function content(payload) {
  const { imageBase64, ...value } = payload;
  return { content: [{ type: 'text', text: JSON.stringify(value) },
    ...(imageBase64 ? [{ type: 'image', mimeType: 'image/png', data: imageBase64 }] : [])] };
}

async function call(name, parameters) {
  if (!names.has(name)) throw new PilotError('unknown_tool', name);
  const local = await ensureHost();
  const settings = await config();
  const args = legacy(name, parameters);
  const tool = aliases[name] ?? name;
  if (tool === 'workstation_status') return workstationStatus(settings);
  if (tool.startsWith('workstation_')) return workstationAction(tool, settings, local, args);
  if (tool.startsWith('cdp_')) return cdp(tool, args, local, settings);
  const route = args.target?.workstation ?? args.workstation ?? 'local';
  if (route !== 'local' && route !== 'sandbox') throw new PilotError('invalid_workstation');
  const endpoint = route === 'sandbox' ? await sandboxEndpoint(settings) : local;
  if (route === 'sandbox' && mutating.has(tool)) {
    try { await hostRequest(local, '/guard', {}); }
    catch (error) {
      await audit(local, { tool: 'workstation_route', method: tool, result: error.code ?? 'error', elapsedMs: 0 });
      throw error;
    }
  }
  const response = await hostRequest(endpoint, '/api/' + tool, args, timeoutFor(args, 60000));
  if (tool === 'gui_status') response.workstation = await workstationStatus(settings);
  if (route === 'sandbox') {
    for (const key of ['path', 'rawPath']) if (response[key]) response[key] = translateShot(endpoint, response[key]);
  }
  if (name === 'desktop_screenshot' && args.path) {
    if (!isAbsolute(args.path) || !args.path.toLowerCase().endsWith('.png')) throw new PilotError('invalid_output_path');
    if (response.path !== args.path) await copyFile(response.path, args.path);
    response.path = args.path;
  }
  return response;
}

async function handle(request) {
  if (request?.jsonrpc !== '2.0' || typeof request.method !== 'string') {
    output({ jsonrpc: '2.0', id: request?.id ?? null, error: { code: -32600, message: 'Invalid Request' } });
    return;
  }
  if (!Object.hasOwn(request, 'id')) return;
  const result = value => output({ jsonrpc: '2.0', id: request.id, result: value });
  switch (request.method) {
    case 'initialize':
      result({ protocolVersion: '2024-11-05', capabilities: { tools: {} }, serverInfo: { name: 't3-gui-pilot', version: '1.0.0' } });
      break;
    case 'ping': result({}); break;
    case 'tools/list': result({ tools }); break;
    case 'tools/call':
      try {
        const parameters = request.params?.arguments ?? {};
        if (!parameters || Array.isArray(parameters) || typeof parameters !== 'object') throw new PilotError('invalid_arguments');
        result(content(await call(request.params?.name, parameters)));
      }
      catch (error) {
        result({ isError: true, ...content({ error: error.code ?? 'tool_error', message: error.message }) });
      }
      break;
    default: output({ jsonrpc: '2.0', id: request.id, error: { code: -32601, message: 'Method not found' } });
  }
}

transport.on('line', line => {
  if (!line.trim()) return;
  let request;
  try { request = JSON.parse(line); }
  catch {
    output({ jsonrpc: '2.0', id: null, error: { code: -32700, message: 'Parse error' } });
    return;
  }
  void handle(request);
});
