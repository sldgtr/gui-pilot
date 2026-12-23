const string = { type: 'string' };
const integer = { type: 'integer' };
const boolean = { type: 'boolean' };
const number = { type: 'number' };
const choice = (...values) => ({ type: 'string', enum: values });
const object = properties => ({ type: 'object', properties, additionalProperties: true });
const array = items => ({ type: 'array', items });
const selection = { name: string, nameRegex: string, automationId: string, controlType: string };
const address = { hwnd: { oneOf: [integer, string] }, windowRef: string, processName: string, titleContains: string };
const where = { x: integer, y: integer, space: choice('window', 'screen') };
const locators = { ref: string, selector: object(selection), ...where };
const shared = { target: object({ ...address, workstation: choice('local', 'sandbox') }),
  workstation: choice('local', 'sandbox'), timeoutMs: integer };
const mouse = { button: choice('left', 'right', 'middle'), double: boolean };
const screenshot = { includeImage: boolean, monitor: integer, ocr: boolean, language: string,
  region: object({ ...where, width: integer, height: integer }) };
const scan = { maxDepth: integer, maxElements: integer };
const foreground = { type: 'boolean', description: 'Set false to veto physical input and focus. Explicit input or focus is subject to host policy.' };
const mode = { mode: choice('auto', 'input'), allowForeground: foreground };
const cmd = { executable: string, args: array(string), cwd: string };
const cdp = { port: integer, targetId: string, timeoutMs: integer };

function define(name, description, properties, required) {
  return { name, description, inputSchema: { ...object(properties), required: required ?? [], additionalProperties: false } };
}

export const aliases = {
  desktop_health: 'gui_status',
  desktop_list_windows: 'gui_windows',
  desktop_screenshot: 'gui_screenshot',
  desktop_uia_inspect: 'gui_snapshot',
  desktop_uia_invoke: 'gui_click',
  desktop_uia_set_value: 'gui_type',
  desktop_send_keys: 'gui_keys',
  desktop_click: 'gui_click'
};

const oldProperties = { ...address, ...selection, ...where, ...scan, ...mouse, path: string, value: string,
  keys: string, query: string, includeImage: boolean, allowForeground: boolean, doubleClick: boolean,
  coordinateSpace: string, hwnd: { oneOf: [integer, string] } };
export const tools = [
  define('gui_release', 'Release foreground control without clearing pause or yield timers.', shared),
  define('gui_status', 'Check host, pause state, DPI, OCR languages and workstation.', shared),
  define('gui_windows', 'List windows and references, optionally filtered by text.', { ...shared, query: string }),
  define('gui_snapshot', 'Get a Set-of-Mark snapshot with window-scoped element references.', { ...shared, ...screenshot, ...scan }),
  define('gui_screenshot', 'Capture a window, monitor, region or the full desktop.', { ...shared, ...screenshot }),
  define('gui_find', 'Find UI Automation elements or OCR text. Use gui_snapshot for references.', {
    ...shared, ...selection, ...scan, ...screenshot, selector: object(selection), text: string, ocrOnly: boolean
  }),
  define('gui_read', 'Read a name, value, selection, text or region via OCR.', {
    ...shared, ...locators, ...screenshot, maxChars: integer
  }),
  define('gui_click', 'Click a reference, selector, OCR text or coordinates in the background by default.', { ...shared, ...locators, ...mode, ...mouse, text: string, language: string }),
  define('gui_type', 'Enter Unicode via UI Automation or window messages.', { ...shared, ...locators, ...mode, text: string,
    behavior: choice('replace', 'append'), append: boolean, submit: boolean }, ['text']),
  define('gui_keys', 'Send keys such as ctrl+a, enter or f5 to the target.', { ...shared, ...locators, ...mode, keys: string }, ['keys']),
  define('gui_scroll', 'Scroll a control vertically or horizontally.', { ...shared, ...locators, ...mode, delta: integer, horizontal: boolean }),
  define('gui_drag', 'Drag from a point or control to coordinates.', { ...shared, ...locators, ...mode, ...mouse, toX: integer, toY: integer,
    steps: integer }, ['toX', 'toY']),
  define('gui_hover', 'Send pointer movement to a target.', { ...shared, ...locators, ...mode }),
  define('gui_window', 'Minimize without activation, post WM_CLOSE or explicitly request focus.', {
    ...shared, ...where, allowForeground: foreground, width: integer, height: integer, enabled: boolean,
    action: choice('restore', 'minimize', 'maximize', 'move', 'resize', 'bottom', 'topmost', 'close', 'focus')
  }, ['action']),
  define('gui_launch', 'Launch a program via CreateProcess without requesting activation.', {
    ...shared, ...cmd, cdpPort: integer, processName: string, waitForWindow: boolean, waitMs: integer
  }, ['executable']),
  define('gui_wait', 'Wait for a window, element, OCR text or visual change.', { ...shared, ...screenshot, ...selection, ...scan,
    selector: object(selection), condition: choice('window', 'element', 'text', 'change'), text: string, pollMs: integer, threshold: number }),
  define('cdp_targets', 'List local Chromium or Electron debugging targets.', cdp),
  define('cdp_snapshot', 'Read interactive page elements and references.', { ...cdp, maxElements: integer }),
  define('cdp_act', 'Click, type, evaluate, navigate or capture a page.', { ...cdp, action: choice('click', 'type', 'eval', 'navigate', 'screenshot'),
    ref: string, selector: string, text: string, append: boolean, submit: boolean, expression: string, url: string, includeImage: boolean }, ['action']),
  define('workstation_status', 'Check Windows Sandbox and remote routing.', {}),
  define('workstation_start', 'Start Windows Sandbox or check an external endpoint.', {
    mappings: array(object({ host: string, guest: string, readOnly: boolean }))
  }),
  define('workstation_stop', 'Stop the Windows Sandbox started by GUI Pilot.', {}),
  define('workstation_exec', 'Run a program or command only on the isolated workstation.', { ...cmd, command: string, timeoutMs: integer }),
  ...Object.keys(aliases).map(name => define(name, 'Legacy alias. Prefer ' + aliases[name] + '.', oldProperties))
];

export function legacy(name, args) {
  if (!aliases[name]) return args;
  const target = Object.fromEntries(Object.keys(address).flatMap(key => args[key] == null ? [] : [[key, args[key]]]));
  args = { ...args, target };
  if (name === 'desktop_uia_invoke' || name === 'desktop_uia_set_value') {
    args.selector = Object.fromEntries(Object.keys(selection).flatMap(key => args[key] == null ? [] : [[key, args[key]]]));
    if (name === 'desktop_uia_set_value') args.text = args.value;
  }
  if (name === 'desktop_click') {
    args.space = 'screen';
    args.double = args.double ?? args.doubleClick;
    args.mode = args.allowForeground === true ? 'input' : 'auto';
  }
  if (name === 'desktop_send_keys') {
    const match = String(args.keys ?? '').match(/^([+^%]*)(?:\{([a-z0-9]+)\}|([a-z0-9]))$/i);
    if (match) {
      const modifiers = [...match[1]].map(char => ({ '^': 'ctrl', '%': 'alt', '+': 'shift' })[char]);
      args.keys = [...modifiers, match[2] ?? match[3]].join('+');
    }
  }
  return args;
}
