import { randomUUID } from 'node:crypto';
import { writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { audit, hostRequest, PilotError, shotsFolder } from './host.mjs';

const defaultRefs = new Map();

function debugOrigin(args) {
  const port = args.port ?? 9222;
  if (!Number.isInteger(port) || port < 1 || port > 65535) throw new PilotError('invalid_cdp_port');
  return new URL('http://127.0.0.1:' + port);
}

async function targets(origin) {
  const response = await fetch(new URL('/json/list', origin), { redirect: 'error', signal: AbortSignal.timeout(2500) });
  if (!response.ok) throw new PilotError('cdp_http_error', String(response.status));
  return await response.json();
}

function safeTarget(target, settings) {
  const defaultTitle = /支付|付款|密码|网上银行|windows security|keepass|1password|bitwarden/i;
  const configured = settings.policy?.blockedTitles ?? [];
  const restricted = configured.some(pattern => {
    const escaped = String(pattern).split(/([*?])/).map(part => part === '*' ? '.*' : part === '?' ? '.' :
      part.replace(/[\\^$+.[\]{}()|]/g, '\\$&')).join('');
    return new RegExp('^' + escaped + '$', 'i').test(target.title ?? '');
  });
  if (defaultTitle.test(target.title ?? '') || restricted) throw new PilotError('blocked_target');
}

async function connect(address, origin, timeoutMs) {
  const url = new URL(address);
  if (url.protocol !== 'ws:' || !['127.0.0.1', 'localhost'].includes(url.hostname) ||
      url.port !== origin.port || !url.pathname.startsWith('/devtools/page/') || url.username || url.password) {
    throw new PilotError('invalid_cdp_socket');
  }
  url.hostname = origin.hostname;
  const client = new WebSocket(url);
  let next = 1;
  const pending = new Map();
  function failAll(error) {
    for (const request of pending.values()) request.reject(error);
  }
  client.addEventListener('message', event => {
    const message = JSON.parse(event.data);
    const request = pending.get(message.id);
    if (!request) return;
    if (message.error) request.reject(new PilotError('cdp_protocol_error', message.error.message));
    else request.resolve(message.result);
  });
  client.addEventListener('error', () => failAll(new PilotError('cdp_socket_error')));
  client.addEventListener('close', () => failAll(new PilotError('cdp_socket_closed')));
  try {
    await new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new PilotError('cdp_connect_timeout')), timeoutMs);
      client.addEventListener('open', () => { clearTimeout(timer); resolve(); }, { once: true });
      client.addEventListener('error', () => { clearTimeout(timer); reject(new PilotError('cdp_socket_error')); }, { once: true });
    });
  } catch (error) {
    client.close();
    throw error;
  }
  return {
    async request(method, params = {}) {
      const id = next++;
      let timer;
      try {
        return await new Promise((resolve, reject) => {
          pending.set(id, { resolve, reject });
          timer = setTimeout(() => reject(new PilotError('cdp_timeout', method)), timeoutMs);
          client.send(JSON.stringify({ id, method, params }));
        });
      } finally { clearTimeout(timer); pending.delete(id); }
    },
    close() { client.close(); }
  };
}

function collect(input) {
  const { registry, generation, limit } = input;
  const nodes = new Map();
  Object.defineProperty(globalThis, registry, { value: { generation, nodes }, configurable: true });
  const candidates = document.querySelectorAll(
    'a[href],button,input,select,textarea,summary,[role="button"],[role="option"],[role="checkbox"],[role="tab"],[contenteditable="true"],[tabindex]'
  );
  function selector(element) {
    if (element.id && document.querySelectorAll('#' + CSS.escape(element.id)).length === 1) return '#' + CSS.escape(element.id);
    const trail = [];
    for (let cursor = element; cursor && cursor.nodeType === 1; cursor = cursor.parentElement) {
      let index = 1;
      for (let previous = cursor.previousElementSibling; previous; previous = previous.previousElementSibling)
        if (previous.localName === cursor.localName) index++;
      trail.unshift(CSS.escape(cursor.localName) + ':nth-of-type(' + index + ')');
    }
    return trail.join(' > ');
  }
  const elements = [];
  for (const element of candidates) {
    if (elements.length >= limit) break;
    const rect = element.getBoundingClientRect();
    if (!rect.width || !rect.height || getComputedStyle(element).visibility === 'hidden') continue;
    const ref = 'e' + (elements.length + 1);
    const password = element.matches('input[type=password]');
    nodes.set(ref, element);
    elements.push({
      ref, selector: selector(element), tag: element.localName, role: element.getAttribute('role'),
      name: (element.getAttribute('aria-label') || element.labels?.[0]?.innerText ||
        element.getAttribute('placeholder') || element.innerText || element.value || '').slice(0, 160),
      value: password ? undefined : element.value?.slice?.(0, 160), isPassword: password,
      disabled: element.matches(':disabled,[aria-disabled=true]'),
      rect: { x: Math.round(rect.x), y: Math.round(rect.y), width: Math.round(rect.width), height: Math.round(rect.height) }
    });
    if (password) elements.at(-1).name = (element.getAttribute('aria-label') || element.getAttribute('placeholder') || '').slice(0, 160);
  }
  return { title: document.title, url: location.href, elements, text: document.body?.innerText.slice(0, 4000), dpiScale: devicePixelRatio };
}

function act(input) {
  const { registry, generation, ref, selector, action, text, append, submit } = input;
  const snapshot = globalThis[registry];
  const node = ref ? snapshot?.generation === generation && snapshot.nodes.get(ref) : document.querySelector(selector);
  if (!node?.isConnected) return { error: ref ? 'stale_ref' : 'element_not_found' };
  if (node.matches('input[type=password]') || node.ownerDocument.activeElement?.matches('input[type=password]'))
    return { error: 'password_field' };
  if (node.matches(':disabled,[aria-disabled=true]')) return { error: 'element_disabled' };
  if (action === 'click') { node.click(); return { method: 'cdp_dom_click' }; }
  if (node.matches('input,textarea')) {
    if (node.readOnly) return { error: 'element_readonly' };
    const prototype = node.localName === 'input' ? HTMLInputElement.prototype : HTMLTextAreaElement.prototype;
    Object.getOwnPropertyDescriptor(prototype, 'value').set.call(node, append ? node.value + text : text);
  } else if (node.isContentEditable) node.textContent = (append ? node.textContent : '') + text;
  else return { error: 'element_not_editable' };
  node.dispatchEvent(new InputEvent('input', { bubbles: true, data: text, inputType: 'insertText', composed: true }));
  node.dispatchEvent(new Event('change', { bubbles: true }));
  if (submit && node.form) node.form.requestSubmit();
  return { method: 'cdp_dom_type' };
}

async function evaluate(socket, expression) {
  const result = await socket.request('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true, userGesture: false });
  if (result.exceptionDetails) throw new PilotError('cdp_evaluation_failed', result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
  return result.result?.value;
}

const registry = '__guiPilot_' + randomUUID().replaceAll('-', '');

export async function cdp(name, args, endpoint, settings, refs = defaultRefs) {
  const origin = debugOrigin(args);
  const start = Date.now();
  const action = args.action;
  const write = name === 'cdp_act' && action !== 'screenshot';
  let target, socket, outcome = 'ok', method;
  try {
    if (name !== 'cdp_targets' && typeof globalThis.WebSocket !== 'function') {
      throw new PilotError('cdp_websocket_unavailable',
        'CDP requires global WebSocket. Run the bridge or plugin with Node.js 22+ and WebSocket enabled.');
    }
    if (write) await hostRequest(endpoint, '/guard', {});
    const pages = (await targets(origin)).filter(target => target.type === 'page' && target.webSocketDebuggerUrl);
    if (name === 'cdp_targets') return { targets: pages.map(({ id, type, title, url }) => ({ id, type, title, url })) };
    target = pages.find(item => !args.targetId || item.id === args.targetId);
    if (!target) throw new PilotError('cdp_target_not_found');
    safeTarget(target, settings);
    const timeout = Math.max(100, Math.min(60000, args.timeoutMs ?? 8000));
    socket = await connect(target.webSocketDebuggerUrl, origin, timeout);
    const key = origin.port + '/' + target.id;
    if (name === 'cdp_snapshot') {
      const generation = randomUUID();
      const result = await evaluate(socket, '(' + collect + ')(' + JSON.stringify({
        registry, generation, limit: Math.min(450, Math.max(1, args.maxElements ?? 150))
      }) + ')');
      if (refs.size >= 100 && !refs.has(key)) refs.delete(refs.keys().next().value);
      refs.set(key, generation);
      return { ...result, targetId: target.id };
    }
    if (action === 'screenshot') {
      const dimensions = await socket.request('Page.getLayoutMetrics');
      const viewport = dimensions.cssVisualViewport;
      const scale = args.includeImage === false ? 1 : Math.min(1, 1280 / Math.max(viewport.clientWidth, viewport.clientHeight));
      const clip = { x: viewport.pageX, y: viewport.pageY, width: viewport.clientWidth, height: viewport.clientHeight, scale };
      const image = await socket.request('Page.captureScreenshot', { format: 'png', fromSurface: true, clip });
      const path = join(await shotsFolder(), 'cdp-' + randomUUID() + '.png');
      await writeFile(path, Buffer.from(image.data, 'base64'));
      return { method: 'cdp_page_capture', path, imageBase64: args.includeImage === false ? undefined : image.data, targetId: target.id };
    }
    await hostRequest(endpoint, '/guard', {});
    if (action === 'navigate') {
      const url = new URL(args.url);
      if (!['http:', 'https:', 'about:', 'data:', 'file:'].includes(url.protocol) || url.username || url.password)
        throw new PilotError('invalid_navigation_url');
      const result = await socket.request('Page.navigate', { url: url.href });
      if (result.errorText) throw new PilotError('cdp_navigation_failed', result.errorText);
      method = 'cdp_navigate';
      return { ...result, method };
    }
    if (action === 'eval') {
      if (typeof args.expression !== 'string') throw new PilotError('expression_required');
      if (await evaluate(socket, '!!document.querySelector("input[type=password]")')) throw new PilotError('password_field');
      await hostRequest(endpoint, '/guard', {});
      method = 'cdp_evaluate';
      return { method, value: await evaluate(socket, args.expression) };
    }
    if (!['click', 'type'].includes(action)) throw new PilotError('invalid_cdp_action');
    if (!args.ref && !args.selector) throw new PilotError('element_required');
    if (action === 'type' && typeof args.text !== 'string') throw new PilotError('text_required');
    const result = await evaluate(socket, '(' + act + ')(' + JSON.stringify({
      registry, generation: refs.get(key), ref: args.ref, selector: args.selector, action, text: args.text,
      append: args.append, submit: args.submit
    }) + ')');
    if (result.error) throw new PilotError(result.error);
    method = result.method;
    return result;
  } catch (error) {
    outcome = error.code ?? 'cdp_error';
    throw error;
  } finally {
    socket?.close();
    if (write) await audit(endpoint, { tool: name, title: target?.title, method, result: outcome, elapsedMs: Date.now() - start });
  }
}
