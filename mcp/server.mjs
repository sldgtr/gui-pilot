#!/usr/bin/env node
import { createInterface } from 'node:readline';
import { call } from './lib/dispatch.mjs';
import { PilotError } from './lib/host.mjs';
import { tools } from './lib/tools.mjs';

const transport = createInterface({ input: process.stdin, crlfDelay: Infinity });
const output = value => process.stdout.write(JSON.stringify(value) + '\n');

function content(payload) {
  const { imageBase64, ...value } = payload;
  return { content: [{ type: 'text', text: JSON.stringify(value) },
    ...(imageBase64 ? [{ type: 'image', mimeType: 'image/png', data: imageBase64 }] : [])] };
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
      result({ protocolVersion: '2024-11-05', capabilities: { tools: {} }, serverInfo: { name: 'gui-pilot', version: '1.3.0' } });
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
