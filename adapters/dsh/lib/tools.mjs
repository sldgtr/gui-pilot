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
const foreground = { type: 'boolean', description: 'false 禁止前台输入和 focus。显式 input 或 focus 默认允许，受宿主策略限制。' };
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
  define('gui_release', '立即结束前台接管，保留暂停和让权冷却。', shared),
  define('gui_status', '检查宿主、暂停状态、屏幕 DPI、OCR 语言和 L4 工位。', shared),
  define('gui_windows', '列窗口与引用，可按窗口或文本过滤。', { ...shared, query: string }),
  define('gui_snapshot', '后台生成 SoM 标注截图和目标窗口的元素 ref。', { ...shared, ...screenshot, ...scan }),
  define('gui_screenshot', '后台截取窗口，或截取全屏、指定显示器及区域。', { ...shared, ...screenshot }),
  define('gui_find', '按 UIA 属性查找元素，可按文本匹配 OCR。元素 ref 从 gui_snapshot 获取。', {
    ...shared, ...selection, ...scan, ...screenshot, selector: object(selection), text: string, ocrOnly: boolean
  }),
  define('gui_read', '读取元素的名称、值、选择或文本，或对指定区域做 OCR。', {
    ...shared, ...locators, ...screenshot, maxChars: integer
  }),
  define('gui_click', '后台点击 ref、selector、OCR 文本或坐标。', { ...shared, ...locators, ...mode, ...mouse, text: string, language: string }),
  define('gui_type', '通过 UIA 或后台消息输入 Unicode。', { ...shared, ...locators, ...mode, text: string,
    behavior: choice('replace', 'append'), append: boolean, submit: boolean }, ['text']),
  define('gui_keys', '向目标发送按键组合，如 ctrl+a、alt+f4、enter 或 f5。', { ...shared, ...locators, ...mode, keys: string }, ['keys']),
  define('gui_scroll', '向目标控件滚动，可水平滚动。', { ...shared, ...locators, ...mode, delta: integer, horizontal: boolean }),
  define('gui_drag', '从目标坐标或控件拖至指定坐标。', { ...shared, ...locators, ...mode, ...mouse, toX: integer, toY: integer,
    steps: integer }, ['toX', 'toY']),
  define('gui_hover', '向目标发送移动消息。', { ...shared, ...locators, ...mode }),
  define('gui_window', 'minimize 请求最小化且不激活，close 发送 WM_CLOSE，focus 请求前台焦点。', {
    ...shared, ...where, allowForeground: foreground, width: integer, height: integer, enabled: boolean,
    action: choice('restore', 'minimize', 'maximize', 'move', 'resize', 'bottom', 'topmost', 'close', 'focus')
  }, ['action']),
  define('gui_launch', '通过 CreateProcess 非激活启动程序。', {
    ...shared, ...cmd, cdpPort: integer, processName: string, waitForWindow: boolean, waitMs: integer
  }, ['executable']),
  define('gui_wait', '等待窗口、元素、OCR 文本或后台图像变化。', { ...shared, ...screenshot, ...selection, ...scan,
    selector: object(selection), condition: choice('window', 'element', 'text', 'change'), text: string, pollMs: integer, threshold: number }),
  define('cdp_targets', '列出本机 Chromium 或 Electron 调试端口的页面。', cdp),
  define('cdp_snapshot', '读取页面交互元素与 ref。', { ...cdp, maxElements: integer }),
  define('cdp_act', '后台点击、输入、求值、导航或截取页面。', { ...cdp, action: choice('click', 'type', 'eval', 'navigate', 'screenshot'),
    ref: string, selector: string, text: string, append: boolean, submit: boolean, expression: string, url: string, includeImage: boolean }, ['action']),
  define('workstation_status', '检查 Windows Sandbox 功能及远端路由状态。', {}),
  define('workstation_start', '启动 Windows Sandbox，或检查配置的外部端点。', {
    mappings: array(object({ host: string, guest: string, readOnly: boolean }))
  }),
  define('workstation_stop', '终止 GUI Pilot 启动的 Windows Sandbox。', {}),
  define('workstation_exec', '仅在 L4 工位中执行程序或命令。', { ...cmd, command: string, timeoutMs: integer }),
  ...Object.keys(aliases).map(name => define(name, '兼容旧名，优先用 ' + aliases[name] + '。', oldProperties))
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
