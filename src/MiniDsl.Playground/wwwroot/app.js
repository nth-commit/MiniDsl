// The playground page: Monaco, wired to a MiniDsl language server through LspClient. The
// server runs in a Web Worker of this page's, in .NET on WebAssembly. playground.json, beside the
// page, names the language, its examples and their companions; the build of a playground app
// writes it. An example's companions are files in other languages, such as code that a run builds
// with the document: each has a tab, and the server has each open, apart from the language's.
'use strict';

const MONACO = 'https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min';
// The worker sits beside this script, in _content/MiniDsl.Playground/, and takes its version (?v=).
const WORKER = new URL(`worker.js${new URL(document.currentScript.src).search}`, document.currentScript.src).href;

// Monaco's workers come from the CDN, so each starts from a data URL that imports the real one.
window.MonacoEnvironment = {
  getWorkerUrl() {
    const source = `self.MonacoEnvironment = { baseUrl: '${MONACO}/' }; importScripts('${MONACO}/vs/base/worker/workerMain.js');`;
    return `data:text/javascript;charset=utf-8,${encodeURIComponent(source)}`;
  },
};

require.config({ paths: { vs: `${MONACO}/vs` } });
require(['vs/editor/editor.main'], () => start().catch(error => setStatus(error.message, 'failed')));

const $ = id => document.getElementById(id);

const state = {
  /** { id, name, extension } */
  language: null,
  /** [{ name, text, companions: [{ name, text }] }] */
  examples: [],
  example: 0,
  client: null,
  model: null,
  /** The example's companions' models, which the server has open. */
  companions: [],
  version: 1,
  /** Resolves when the server has the document open. */
  ready: Promise.resolve(),
  legend: null,
  tokensChanged: null,
  traffic: [],
};

let editor;

async function start() {
  defineTheme();
  editor = monaco.editor.create($('editor'), {
    theme: 'minidsl',
    automaticLayout: true,
    fontSize: 14,
    minimap: { enabled: false },
    renderWhitespace: 'boundary',
    'semanticHighlighting.enabled': true,
    quickSuggestions: { other: true, comments: false, strings: false },
  });

  // no-cache: the browser asks the host whether its copy is current, so a new deploy's examples show.
  const settings = await fetch('playground.json', { cache: 'no-cache' }).then(response => response.json());
  state.language = settings.language;
  const read = path => fetch(`examples/${path}.txt`, { cache: 'no-cache' }).then(response => response.text());
  state.examples = await Promise.all(settings.examples.map(async name => ({
    name,
    text: await read(encodeURIComponent(name)),
    companions: await Promise.all((settings.companions ?? []).filter(c => c.example === name).map(async c => ({
      name: c.name,
      text: await read(`${encodeURIComponent(name)}/${encodeURIComponent(c.name)}`),
    }))),
  })));
  $('example').replaceChildren(...state.examples.map((e, i) => new Option(e.name, i)));
  $('example').onchange = () => showExample(Number($('example').value));
  $('reset').onclick = () => showExample(state.example);
  $('run').onclick = () => run();
  editor.addCommand(monaco.KeyMod.CtrlCmd | monaco.KeyCode.Enter, () => run());

  const wanted = state.examples.findIndex(e => e.name === decodeURIComponent(location.hash.slice(1)));
  registerLanguage(state.language);
  await open(Math.max(wanted, 0));
}

/** Starts the server and opens an example. */
async function open(example) {
  const language = state.language;
  state.example = example;
  $('example').value = String(example);

  openDocument(example);

  setStatus(`Starting the ${language.name} server…`);
  note(`Starting the ${language.name} server`);
  const started = performance.now();
  const client = new LspClient(workerTransport(WORKER), {
    onNotification: (method, params) => notification(method, params),
    // The server asks the page for packages: in a browser, nothing else can fetch them.
    onRequest: (method, params) => packageRequests[method]?.(params),
    onTraffic: entry => traffic(entry),
    onClose: () => setStatus(`The ${language.name} server stopped. Reload the page to restart it.`, 'failed'),
  });
  state.client = client;

  state.ready = (async () => {
    await client.connect();
    const result = await client.request('initialize', {
      processId: null,
      clientInfo: { name: 'MiniDsl playground' },
      rootUri: null,
      workspaceFolders: null,
      // The server asks for packages with nuget/download and nuget/versions when the page says it answers them.
      capabilities: { ...clientCapabilities, experimental: { nugetPackages: true } },
    });
    const ms = performance.now() - started;
    client.notify('initialized', {});
    sendOpen();
    // A language with a run says so; the page then offers it (see run).
    $('run').hidden = !result.capabilities?.experimental?.run;
    const legend = result.capabilities?.semanticTokensProvider?.legend;
    if (legend) registerTokens(language.id, legend);
    setStatus(`${language.name} server · started in ${Math.round(ms)} ms`, 'connected');
  })();

  try {
    await state.ready;
    state.tokensChanged?.fire();
    refreshOutline();
  } catch (error) {
    setStatus(error.message, 'failed');
  }
}

/**
 * Puts an example in the editor, as a document of its own name, with its original text: the
 * server closes the last example's document and opens this one's. A language may read the name,
 * as Nosfy names a rule set's class after its file.
 */
function showExample(index) {
  state.example = index;
  $('example').value = String(index);
  history.replaceState(null, '', `#${encodeURIComponent(state.examples[index].name)}`);
  showPackages([]);
  const closed = state.model.uri.toString();
  state.model.dispose();
  openDocument(index);
  showDiagnostics([]);
  state.ready.then(() => {
    state.client.notify('textDocument/didClose', { textDocument: { uri: closed } });
    sendOpen();
  }, () => {});
}

/** Makes the example's model, the document, and shows it. The server sees each change. */
function openDocument(index) {
  const example = state.examples[index];
  const uri = monaco.Uri.file(`/playground/${example?.name ?? `example${state.language.extension}`}`);
  const model = monaco.editor.createModel(example?.text ?? '', state.language.id, uri);
  state.model = model;
  editor.setModel(model);
  model.onDidChangeContent(() => {
    state.version++;
    state.client?.notify('textDocument/didChange', {
      textDocument: { uri: model.uri.toString(), version: state.version },
      contentChanges: [{ text: model.getValue() }],
    });
  });
}

/** Opens the document on the server, then its companions. */
function sendOpen() {
  const model = state.model;
  state.client.notify('textDocument/didOpen', {
    textDocument: { uri: model.uri.toString(), languageId: state.language.id, version: state.version, text: model.getValue() },
  });
  openCompanions();
}

/** Closes the last example's companions, then opens this one's, each in a model of its own, and shows their tabs. */
function openCompanions() {
  for (const model of state.companions) {
    state.client.notify('textDocument/didClose', { textDocument: { uri: model.uri.toString() } });
    model.dispose();
  }

  const example = state.examples[state.example];
  state.companions = (example?.companions ?? []).map(companion => {
    const uri = monaco.Uri.file(`/playground/${companion.name}`);
    const extension = companion.name.slice(companion.name.lastIndexOf('.'));
    const languageId = monaco.languages.getLanguages().find(l => l.extensions?.includes(extension))?.id ?? 'plaintext';
    const model = monaco.editor.createModel(companion.text, languageId, uri);
    let version = 1;
    model.onDidChangeContent(() => state.client.notify('textDocument/didChange', {
      textDocument: { uri: uri.toString(), version: ++version },
      contentChanges: [{ text: model.getValue() }],
    }));
    state.client.notify('textDocument/didOpen', { textDocument: { uri: uri.toString(), languageId, version, text: companion.text } });
    return model;
  });

  showTab(state.model);
  $('tabs').hidden = state.companions.length === 0;
  const tab = (model, name) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = name;
    button.onclick = () => showTab(model);
    button.model = model;
    return button;
  };
  $('tabs').replaceChildren(tab(state.model, example?.name ?? ''), ...state.companions.map((model, i) => tab(model, example.companions[i].name)));
  markTab();
}

/** Puts a model in the editor: the document's or a companion's. */
function showTab(model) {
  if (editor.getModel() !== model) editor.setModel(model);
  markTab();
}

function markTab() {
  for (const button of $('tabs').children) button.classList.toggle('active', button.model === editor.getModel());
}

/** Runs the document, when the server says it can, and shows the output. The server has the text: each change went before. */
async function run() {
  if ($('run').hidden || $('run').disabled) return;
  $('run').disabled = true;
  $('output-panel').hidden = false;
  $('output').className = '';
  $('output').textContent = '';
  $('output-summary').textContent = 'running…';
  const started = performance.now();
  try {
    await state.ready;
    const result = await state.client.request('minidsl/run', { textDocument: { uri: state.model.uri.toString() } });
    const ms = Math.round(performance.now() - started);
    $('output').textContent = result?.output ?? '';
    $('output').className = result?.succeeded === false ? 'failed' : '';
    $('output-summary').textContent = `${result?.succeeded === false ? 'failed' : 'ran'} in ${ms} ms`;
  } catch (error) {
    $('output').textContent = error.message;
    $('output').className = 'failed';
    $('output-summary').textContent = 'failed';
  } finally {
    $('run').disabled = false;
  }
}

function notification(method, params) {
  if (method === 'textDocument/publishDiagnostics' && params.uri === state.model.uri.toString()) {
    showDiagnostics(params.diagnostics);
    refreshOutline();
  }
}

// ---------------------------------------------------------------------------------------------
// Monaco providers. Each asks the current server about the current model.

/** Asks the server, once it has the document open; null when the model has gone or the server failed. */
async function ask(model, method, params) {
  if (model !== state.model) return null;
  try {
    await state.ready;
    return await state.client.request(method, { textDocument: { uri: model.uri.toString() }, ...params });
  } catch {
    return null;
  }
}

const toPosition = position => ({ line: position.lineNumber - 1, character: position.column - 1 });
const toRange = range => new monaco.Range(range.start.line + 1, range.start.character + 1, range.end.line + 1, range.end.character + 1);

function registerLanguage(language) {
  const id = language.id;

  monaco.languages.register({ id, extensions: [language.extension] });
  // The server colors the words; Monaco's own tokenizer only finds comments, which the parser never sees.
  monaco.languages.setMonarchTokensProvider(id, {
    tokenizer: { root: [[/\/\/.*$/, 'comment']] },
  });
  monaco.languages.setLanguageConfiguration(id, {
    comments: { lineComment: '//' },
    brackets: [['(', ')'], ['[', ']'], ['{', '}']],
    autoClosingPairs: [{ open: '(', close: ')' }, { open: '[', close: ']' }, { open: '"', close: '"' }],
  });

  monaco.languages.registerCompletionItemProvider(id, {
    async provideCompletionItems(model, position, context) {
      const result = await ask(model, 'textDocument/completion', {
        position: toPosition(position),
        context: { triggerKind: context.triggerKind === 0 ? 1 : 2, triggerCharacter: context.triggerCharacter },
      });
      const items = Array.isArray(result) ? result : result?.items ?? [];
      const word = model.getWordUntilPosition(position);
      const fallback = new monaco.Range(position.lineNumber, word.startColumn, position.lineNumber, word.endColumn);
      return {
        suggestions: items.map(item => ({
          label: item.label,
          kind: completionKind(item.kind),
          detail: item.detail,
          documentation: typeof item.documentation === 'string' ? item.documentation : item.documentation?.value,
          sortText: item.sortText,
          filterText: item.filterText,
          insertText: item.textEdit?.newText ?? item.insertText ?? item.label,
          range: item.textEdit?.range ? toRange(item.textEdit.range) : fallback,
        })),
      };
    },
  });

  monaco.languages.registerDocumentSymbolProvider(id, {
    async provideDocumentSymbols(model) {
      return toSymbols(await ask(model, 'textDocument/documentSymbol', {}) ?? []);
    },
  });

  monaco.languages.registerDefinitionProvider(id, {
    async provideDefinition(model, position) {
      const result = await ask(model, 'textDocument/definition', { position: toPosition(position) });
      return toLocations(result);
    },
  });

  monaco.languages.registerReferenceProvider(id, {
    async provideReferences(model, position, context) {
      const result = await ask(model, 'textDocument/references', {
        position: toPosition(position),
        context: { includeDeclaration: context.includeDeclaration },
      });
      return toLocations(result);
    },
  });
}

/** Registers semantic tokens once the server has said its legend. */
function registerTokens(id, legend) {
  state.legend = legend;
  state.tokensChanged = new monaco.Emitter();
  monaco.languages.registerDocumentSemanticTokensProvider(id, {
    onDidChange: state.tokensChanged.event,
    getLegend: () => state.legend,
    async provideDocumentSemanticTokens(model) {
      const result = await ask(model, 'textDocument/semanticTokens/full', {});
      return result ? { data: new Uint32Array(result.data), resultId: result.resultId } : null;
    },
    releaseDocumentSemanticTokens() {},
  });
}

function toLocations(result) {
  if (!result) return [];
  const locations = Array.isArray(result) ? result : [result];
  return locations.map(location => ({
    uri: monaco.Uri.parse(location.uri ?? location.targetUri),
    range: toRange(location.range ?? location.targetSelectionRange),
  }));
}

/** LSP's SymbolKind counts from 1 and Monaco's from 0, in the same order. */
function toSymbols(symbols) {
  return symbols.map(symbol => ({
    name: symbol.name,
    detail: symbol.detail ?? '',
    kind: symbol.kind - 1,
    tags: [],
    range: toRange(symbol.range),
    selectionRange: toRange(symbol.selectionRange),
    children: toSymbols(symbol.children ?? []),
  }));
}

const completionKinds = [
  null, 'Text', 'Method', 'Function', 'Constructor', 'Field', 'Variable', 'Class', 'Interface', 'Module', 'Property', 'Unit', 'Value',
  'Enum', 'Keyword', 'Snippet', 'Color', 'File', 'Reference', 'Folder', 'EnumMember', 'Constant', 'Struct', 'Event', 'Operator', 'TypeParameter',
];

const completionKind = kind => monaco.languages.CompletionItemKind[completionKinds[kind] ?? 'Text'];

// ---------------------------------------------------------------------------------------------
// Packages from this browser. The server sends no package to a feed of its own: it asks the page,
// which downloads from nuget.org. nuget.org allows any page to read its API.

let packageBase;

/** nuget.org's PackageBaseAddress, from its service index, where each package's versions and .nupkg files are. */
function packageBaseAddress() {
  packageBase ??= fetch('https://api.nuget.org/v3/index.json')
    .then(response => response.json())
    .then(index => index.resources.find(r => r['@type'] === 'PackageBaseAddress/3.0.0')['@id']);
  return packageBase;
}

const packageRequests = {
  /** { id, version } → { data }, the .nupkg in base64, or null when nuget.org has no such package. */
  async 'nuget/download'({ id, version }) {
    const started = performance.now();
    const base = await packageBaseAddress();
    const lower = id.toLowerCase();
    const response = await fetch(`${base}${lower}/${version.toLowerCase()}/${lower}.${version.toLowerCase()}.nupkg`);
    if (response.status === 404) {
      addPackage({ id, version, status: 'not found', ms: performance.now() - started });
      return null;
    }

    if (!response.ok) throw new Error(`nuget.org answered ${response.status} for ${id} ${version}`);
    const blob = await response.blob();
    addPackage({ id, version, bytes: blob.size, ms: performance.now() - started });
    return { data: await base64(blob) };
  },

  /** { id } → { versions }, empty when nuget.org has no such package. */
  async 'nuget/versions'({ id }) {
    const base = await packageBaseAddress();
    const response = await fetch(`${base}${id.toLowerCase()}/index.json`);
    if (response.status === 404) return { versions: [] };
    if (!response.ok) throw new Error(`nuget.org answered ${response.status} for ${id}'s versions`);
    return { versions: (await response.json()).versions };
  },
};

function base64(blob) {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(reader.result.slice(reader.result.indexOf(',') + 1));
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(blob);
  });
}

let packages = [];

function addPackage(entry) {
  showPackages([...packages, entry]);
}

function showPackages(list) {
  packages = list;
  $('packages-section').hidden = list.length === 0;
  const total = list.reduce((sum, p) => sum + (p.bytes ?? 0), 0);
  $('package-count').textContent = list.length ? `${list.length} downloaded, ${(total / 1024 / 1024).toFixed(1)} MB` : '';
  $('packages').replaceChildren(...list.map(p => item(
    [span(p.id), span(p.version, 'kind'), span(p.status ?? `${Math.round(p.bytes / 1024)} KB, ${Math.round(p.ms)} ms`, 'where')],
    () => {})));
}

// ---------------------------------------------------------------------------------------------
// Diagnostics, outline and traffic panels.

const severities = { 1: 'Error', 2: 'Warning', 3: 'Info', 4: 'Hint' };

function showDiagnostics(diagnostics) {
  const model = state.model;
  const markers = diagnostics.map(diagnostic => {
    const range = widen(model, toRange(diagnostic.range));
    return {
      severity: monaco.MarkerSeverity[severities[diagnostic.severity ?? 1]],
      message: diagnostic.message,
      source: diagnostic.source,
      code: diagnostic.code === undefined ? undefined : String(diagnostic.code),
      startLineNumber: range.startLineNumber,
      startColumn: range.startColumn,
      endLineNumber: range.endLineNumber,
      endColumn: range.endColumn,
    };
  });
  monaco.editor.setModelMarkers(model, 'lsp', markers);

  const errors = diagnostics.filter(d => (d.severity ?? 1) === 1).length;
  $('problem-count').textContent = diagnostics.length ? `${errors} errors, ${diagnostics.length - errors} warnings` : '';
  $('problems').replaceChildren(...(diagnostics.length
    ? diagnostics.map((diagnostic, i) => {
      const severity = (severities[diagnostic.severity ?? 1] ?? 'Error').toLowerCase();
      const where = `${diagnostic.range.start.line + 1}:${diagnostic.range.start.character + 1}`;
      const code = diagnostic.code ? ` ${diagnostic.code}` : '';
      return item(
        [span(severity === 'error' ? '✕' : '!', severity), span(`${diagnostic.message}`), span(`${diagnostic.source ?? ''}${code} ${where}`, 'where')],
        () => reveal(markers[i]),
        'problem');
    })
    : [empty('No problems')]));
}

/** A diagnostic at the end of a line has no width; Monaco then shows nothing, so it gets one character. */
function widen(model, range) {
  if (!range.isEmpty()) return range;
  const line = range.startLineNumber;
  const end = model.getLineMaxColumn(Math.min(line, model.getLineCount()));
  return range.startColumn < end
    ? new monaco.Range(line, range.startColumn, line, range.startColumn + 1)
    : new monaco.Range(line, Math.max(1, range.startColumn - 1), line, range.startColumn);
}

let outlineVersion = 0;

async function refreshOutline() {
  const version = ++outlineVersion;
  const symbols = await ask(state.model, 'textDocument/documentSymbol', {});
  if (version !== outlineVersion || !symbols) return;
  $('outline').replaceChildren(...(symbols.length ? symbols.map(outlineItem) : [empty('No symbols')]));
}

const symbolKinds = [null, 'file', 'module', 'namespace', 'package', 'class', 'method', 'property', 'field', 'constructor', 'enum', 'interface', 'function', 'variable', 'constant', 'string', 'number', 'boolean', 'array', 'object', 'key', 'null', 'enum member', 'struct', 'event', 'operator', 'type param'];

function outlineItem(symbol) {
  const range = toRange(symbol.selectionRange);
  const li = item([span(symbolKinds[symbol.kind] ?? '', 'kind'), span(symbol.name)], () => reveal({
    startLineNumber: range.startLineNumber, startColumn: range.startColumn, endLineNumber: range.endLineNumber, endColumn: range.endColumn,
  }));
  if (symbol.children?.length) {
    const children = document.createElement('ul');
    children.append(...symbol.children.map(outlineItem));
    li.append(children);
  }
  return li;
}

function reveal(range) {
  showTab(state.model);
  editor.setSelection(range);
  editor.revealRangeInCenterIfOutsideViewport(range);
  editor.focus();
}

function item(parts, onClick, className) {
  const li = document.createElement('li');
  const div = document.createElement('div');
  div.className = `item${className ? ` ${className}` : ''}`;
  div.append(...parts);
  div.onclick = onClick;
  li.append(div);
  return li;
}

function span(text, className) {
  const element = document.createElement('span');
  element.textContent = text;
  if (className) element.className = className;
  return element;
}

function empty(text) {
  const li = document.createElement('li');
  li.className = 'empty';
  li.textContent = text;
  return li;
}

function setStatus(text, className) {
  $('status').textContent = text;
  $('status').className = `status${className ? ` ${className}` : ''}`;
}

const MAX_TRAFFIC = 300;
let requests = 0;
let totalMs = 0;

function traffic(entry) {
  const li = document.createElement('li');
  if (entry.direction === 'out' && entry.kind === 'response') {
    li.className = 'out';
    li.append(`→ ${entry.method} #${entry.id} answered `, span(`${entry.ms.toFixed(0)} ms`, 'ms'), entry.error ? ` error: ${entry.error.message}` : describe(entry.method, entry.result, 'answer'));
  } else if (entry.direction === 'out') {
    li.className = 'out';
    li.textContent = `→ ${entry.method}${entry.id ? ` #${entry.id}` : ''}${describe(entry.method, entry.params, 'out')}`;
  } else if (entry.kind === 'response') {
    requests++;
    totalMs += entry.ms;
    li.className = 'in';
    li.append(`← ${entry.method} #${entry.id} `, span(`${entry.ms.toFixed(1)} ms`, 'ms'), entry.error ? ` error: ${entry.error.message}` : describe(entry.method, entry.result, 'in'));
  } else {
    li.className = 'in';
    li.textContent = `← ${entry.method}${entry.id ? ` #${entry.id}` : ''}${describe(entry.method, entry.params, 'in')}`;
  }
  append(li);
  $('traffic-summary').textContent = requests ? `${requests} requests, ${(totalMs / requests).toFixed(1)} ms average round trip` : '';
}

function note(text) {
  const li = document.createElement('li');
  li.className = 'note';
  li.textContent = `· ${text}`;
  append(li);
}

function append(li) {
  const list = $('traffic');
  const atBottom = list.scrollTop + list.clientHeight >= list.scrollHeight - 4;
  list.append(li);
  while (list.children.length > MAX_TRAFFIC) list.firstElementChild.remove();
  if (atBottom) list.scrollTop = list.scrollHeight;
}

/** A short summary of a message's payload for the traffic log. */
function describe(method, payload, direction) {
  if (!payload) return direction === 'answer' && method === 'nuget/download' ? ': not found' : '';
  const at = p => p ? ` at ${p.line + 1}:${p.character + 1}` : '';
  switch (method) {
    case 'textDocument/didChange': return ` v${payload.textDocument.version}, ${payload.contentChanges[0].text.length} chars`;
    case 'textDocument/didOpen': return ` ${payload.textDocument.uri}, ${payload.textDocument.text.length} chars`;
    case 'textDocument/publishDiagnostics': return ` ${payload.diagnostics.length} diagnostics`;
    case 'textDocument/completion':
      return direction === 'out' ? at(payload.position) : `: ${(Array.isArray(payload) ? payload : payload.items ?? []).map(i => i.label).join(' ') || 'nothing'}`;
    case 'textDocument/definition':
    case 'textDocument/references':
      if (direction === 'out') return at(payload.position);
      return `: ${(Array.isArray(payload) ? payload : [payload]).map(l => `${l.range.start.line + 1}:${l.range.start.character + 1}`).join(', ')}`;
    case 'nuget/download':
      if (direction === 'answer') return payload?.data ? `: ${Math.round(payload.data.length * 3 / 4 / 1024)} KB` : ': not found';
      return ` ${payload.id} ${payload.version}`;
    case 'minidsl/run':
      return direction === 'in' ? `: ${payload.succeeded ? 'succeeded' : 'failed'}, ${payload.output.split('\n').length} lines` : '';
    case 'nuget/versions':
      return direction === 'answer' ? `: ${payload.versions.length} versions` : ` ${payload.id}`;
    case 'textDocument/semanticTokens/full': return direction === 'in' ? `: ${payload.data.length / 5} tokens` : '';
    case 'textDocument/documentSymbol': return direction === 'in' ? `: ${payload.length} symbols` : '';
    default: return '';
  }
}

/** Colors for the server's semantic token types, on Visual Studio Code's dark theme. */
function defineTheme() {
  monaco.editor.defineTheme('minidsl', {
    base: 'vs-dark',
    inherit: true,
    semanticHighlighting: true,
    rules: [
      { token: 'comment', foreground: '6A9955' },
      { token: 'keyword', foreground: 'C586C0' },
      { token: 'modifier', foreground: '569CD6' },
      { token: 'operator', foreground: 'D4D4D4' },
      { token: 'number', foreground: 'B5CEA8' },
      { token: 'string', foreground: 'CE9178' },
      { token: 'variable', foreground: '9CDCFE' },
      { token: 'variable.declaration', foreground: '9CDCFE', fontStyle: 'bold' },
      { token: 'function', foreground: 'DCDCAA' },
      { token: 'function.declaration', foreground: 'DCDCAA', fontStyle: 'bold' },
      { token: 'method', foreground: 'DCDCAA', fontStyle: 'italic' },
      { token: 'type', foreground: '4EC9B0' },
      { token: 'namespace', foreground: '4EC9B0' },
      { token: 'enumMember', foreground: '4FC1FF' },
      { token: 'enumMember.declaration', foreground: '4FC1FF', fontStyle: 'bold' },
      { token: 'property', foreground: '9CDCFE' },
      { token: 'parameter', foreground: '9CDCFE' },
      { token: 'macro', foreground: '569CD6' },
    ],
    colors: {},
  });
}
