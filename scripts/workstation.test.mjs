import test from 'node:test';
import assert from 'node:assert/strict';
import { buildWsb, guestBootstrap, translateShot } from '../mcp/lib/workstation.mjs';

test('Windows Sandbox configuration maps only the intended folders and hardens redirection', () => {
  const document = buildWsb({
    installRoot: 'D:\\Tools\\Pilot & Co',
    sharePath: 'C:\\Fixtures\\Share',
    appsPath: 'D:\\Apps',
    mappings: [{ host: 'D:\\A&B', guest: 'C:\\Extra' }]
  });
  assert.match(document, /Pilot &amp; Co/);
  assert.match(document, /A&amp;B/);
  assert.match(document, /<SandboxFolder>C:\\GuiPilot<\/SandboxFolder><ReadOnly>true/);
  assert.match(document, /<SandboxFolder>C:\\Share<\/SandboxFolder><ReadOnly>false/);
  assert.match(document, /<SandboxFolder>C:\\Extra<\/SandboxFolder><ReadOnly>true/);
  assert.match(document, /<ClipboardRedirection>Disable/);
  assert.match(document, /<AudioInput>Disable/);
  assert.match(document, /<VideoInput>Disable/);
  assert.match(document, /<Networking>Enable/);
  assert.match(document, /<VGpu>Enable/);
  assert.match(document, /C:\\Share\\start-host\.cmd/);
  assert.match(guestBootstrap, /GuiPilot\.Host\.exe.*--mode sandbox --bind 0\.0\.0\.0 --port 38420.*--announce/);
  assert.throws(() => buildWsb({ mappings: [{ host: 'D:\\Other', guest: 'C:\\Share\\nested' }] }),
    { code: 'overlapping_workspace_mapping' });
  assert.throws(() => buildWsb({ mappings: [{ host: 'D:\\Other', guest: 'C:\\Share\\..' }] }),
    { code: 'overlapping_workspace_mapping' });
});

test('remote screenshots translate only paths below the configured guest share', () => {
  const endpoint = { sharePath: 'D:\\GuiPilot\\Share', guestSharePath: 'C:\\Share' };
  assert.equal(translateShot(endpoint, 'C:\\Share\\shots\\one.png'), 'D:\\GuiPilot\\Share\\shots\\one.png');
  assert.throws(() => translateShot(endpoint, 'C:\\Windows\\one.png'), { code: 'invalid_remote_shot' });
});
