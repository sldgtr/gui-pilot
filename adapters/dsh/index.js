import { setTimeout as delay } from 'node:timers/promises';
import { execute, healthy, main, taskName } from './lib/host.mjs';
import { call } from './lib/dispatch.mjs';
import { tools } from './lib/tools.mjs';

export const name = 'dsh-gui-pilot';
export const inject = ['tools'];
const help = 'Install GuiPilot.Host.exe from https://github.com/213846132-byte/gui-pilot/releases ' +
  'and start it in your Windows desktop session, then retry gui_status.';

export function apply(ctx, config = {}) {
  const url = new URL(config.hostUrl ?? main.url);
  if (url.hostname !== '127.0.0.1' || url.protocol !== 'http:' || url.username || url.password ||
      url.pathname !== '/' || url.search || url.hash) throw Error('Expected a local GUI Pilot HTTP endpoint');
  const local = { ...main, url: url.origin };
  const refs = new Map();
  ctx.effect?.(() => () => refs.clear());
  const task = config.taskName ?? taskName;
  async function connect(signal) {
    signal?.throwIfAborted();
    if (await healthy(local)) return local;
    signal?.throwIfAborted();
    try {
      await execute('schtasks.exe', ['/Run','/TN',task], { windowsHide:true, timeout:2500, signal });
    } catch {
      signal?.throwIfAborted();
      throw Error(help);
    }
    for (let i=0; i<30; i++) {
      await delay(250, undefined, {signal});
      if (await healthy(local)) return local;
    }
    throw Error(help);
  }
  for (const {name, description, inputSchema} of tools) {
    if (!/^(gui|cdp|workstation)_/.test(name)) continue;
    ctx.tools.register({
      name, description, parameters: inputSchema,
      output: {
        schema: { type: 'object', properties: {}, additionalProperties: true },
        render(_args, {pilotImage, ...data}) {
          return [{ type:'text', text:JSON.stringify(data) },
            ...(pilotImage ? [{type:'image', attachment:pilotImage}] : [])];
        }
      },
      async execute(args, {signal} = {}) {
        const { imageBase64, ...value } = await call(name, args, async () => {
          const host = await connect(signal);
          signal?.throwIfAborted();
          return host;
        }, refs);
        signal?.throwIfAborted();
        if (imageBase64) {
          try {
            value.pilotImage = await ctx.attachments.saveImage({
              data: Buffer.from(imageBase64, 'base64'), mediaType: 'image/png'
            });
          } catch {
            value.imageNotice = 'Attachment unavailable. Inspect the saved screenshot path.';
          }
        }
        return JSON.parse(JSON.stringify(value));
      }
    });
  }
}
