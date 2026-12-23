#!/usr/bin/env node
const command = process.argv[2];
try {
  if (command === 'mcp') await import('../mcp/server.mjs');
  else if (process.argv.includes('--help')) console.log(
    'gui-pilot [setup] [--harness codex|claude|cursor|windsurf|gemini|opencode|dsh|all] [--skill] [--download-host] [--apply]\n' +
    'gui-pilot install-host [--apply]\ngui-pilot doctor\ngui-pilot mcp\nSetup and installation default to --dry-run.');
  else await import('../scripts/setup-harness.mjs');
} catch (error) {
  console.error('GUI Pilot:', error.message);
  process.exitCode = 1;
}
