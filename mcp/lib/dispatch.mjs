import { copyFile } from 'node:fs/promises';
import { isAbsolute } from 'node:path';
import { audit, config, ensureHost, hostRequest, PilotError, timeoutFor } from './host.mjs';
import { cdp } from './cdp.mjs';
import { sandboxEndpoint, translateShot, workstationAction, workstationStatus } from './workstation.mjs';
import { aliases, legacy, tools } from './tools.mjs';

const names = new Set(tools.map(tool => tool.name));
const mutating = new Set(['gui_click', 'gui_type', 'gui_keys', 'gui_scroll', 'gui_drag', 'gui_hover', 'gui_launch', 'gui_window']);

export async function call(name, parameters, connect = ensureHost, refs) {
  if (!names.has(name)) throw new PilotError('unknown_tool', name);
  const local = await connect();
  const settings = await config();
  const args = legacy(name, parameters);
  const tool = aliases[name] ?? name;
  if (tool === 'workstation_status') return workstationStatus(settings);
  if (tool.startsWith('workstation_')) return workstationAction(tool, settings, local, args);
  if (tool.startsWith('cdp_')) return cdp(tool, args, local, settings, refs);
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
