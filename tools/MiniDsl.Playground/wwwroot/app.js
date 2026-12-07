// The playground page: Monaco, wired to a MiniDsl language server through LspClient.
'use strict';

const MONACO = 'https://cdn.jsdelivr.net/npm/monaco-editor@0.52.2/min';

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
  languages: [],
  language: null,
  example: 0,
  client: null,
  model: null,
  version: 1,
  /** Resolves when the current server has the document open. */
  ready: Promise.resolve(),
  legends: new Map(),
  registered: new Set(),
  tokensChanged: new Map(),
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

  state.languages = await fetch('api/languages').then(response => response.json());
  for (const language of state.languages) {
    const option = new Option(language.unavailable ? `${language.name} (unavailable)` : language.name, language.id);
    option.disabled = !!language.unavailable;
    $('language').add(option);
  }

  $('language').onchange = () => open(byId($('language').value), 0);
  $('example').onchange = () => showExample(Number($('example').value));
  $('reset').onclick = () => showExample(state.example);

  const wanted = byId(location.hash.slice(1));
  const first = wanted && !wanted.unavailable ? wanted : state.languages.find(l => !l.unavailable);
  await open(first, 0);
}

const byId = id => state.languages.find(language => language.id === id);

/** Starts a server for the language and opens one of its examples. */
async function open(language, example) {
  state.client?.close();
  state.model?.dispose();
  state.language = language;
  state.example = example;
  state.version = 1;
  history.replaceState(null, '', `#${language.id}`);
  $('language').value = language.id;
  $('example').replaceChildren(...language.examples.map((e, i) => new Option(e.name, i)));
  $('example').value = String(example);

  registerLanguage(language);
  const uri = monaco.Uri.parse(`file:///playground/example${language.extension}`);
  const model = monaco.editor.createModel(language.examples[example]?.text ?? '', language.id, uri);
  state.model = model;
  editor.setModel(model);
  model.onDidChangeContent(() => {
    state.version++;
    state.client?.notify('textDocument/didChange', {
      textDocument: { uri: model.uri.toString(), version: state.version },
      contentChanges: [{ text: model.getValue() }],
    });
  });

  setStatus(`Starting the ${language.name} server…`);
  note(`Starting the ${language.name} server`);
  const scheme = location.protocol === 'https:' ? 'wss' : 'ws';
  const client = new LspClient(`${scheme}://${location.host}/lsp/${language.id}`, {
    onNotification: (method, params) => client === state.client && notification(method, params),
    onTraffic: entry => traffic(entry),
    onClose: () => {
      if (client === state.client) setStatus(`The ${language.name} server stopped. Pick the language again to restart it.`, 'failed');
    },
  });
  state.client = client;

  state.ready = (async () => {
    await client.connect();
    const started = performance.now();
    const result = await client.request('initialize', {
      processId: null,
      clientInfo: { name: 'MiniDsl playground' },
      rootUri: null,
      workspaceFolders: null,
      capabilities: clientCapabilities,
    });
    const ms = performance.now() - started;
    const legend = result.capabilities?.semanticTokensProvider?.legend
      ?? client.registrations.find(r => r.method === 'textDocument/semanticTokens')?.registerOptions?.legend;
    client.notify('initialized', {});
    client.notify('textDocument/didOpen', {
      textDocument: { uri: model.uri.toString(), languageId: language.id, version: state.version, text: model.getValue() },
    });
    if (legend) registerTokens(language.id, legend);
    setStatus(`${language.name} server · initialized in ${Math.round(ms)} ms`, 'connected');
  })();

  try {
    await state.ready;
    state.tokensChanged.get(language.id)?.fire();
    refreshOutline();
  } catch (error) {
    setStatus(error.message, 'failed');
  }
}

/** Puts an example's text in the editor; the server sees it as a change. */
function showExample(index) {
  state.example = index;
  $('example').value = String(index);
  state.model.setValue(state.language.examples[index]?.text ?? '');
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
  if (state.registered.has(language.id)) return;
  state.registered.add(language.id);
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
  state.legends.set(id, legend);
  if (state.tokensChanged.has(id)) return;
  const changed = new monaco.Emitter();
  state.tokensChanged.set(id, changed);
  monaco.languages.registerDocumentSemanticTokensProvider(id, {
    onDidChange: changed.event,
    getLegend: () => state.legends.get(id),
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
  if (entry.direction === 'out') {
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
  if (!payload) return '';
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
