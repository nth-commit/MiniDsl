// A JSON-RPC client for one language server, over a transport that carries one JSON-RPC
// message at a time: a Web Worker that runs the server in this browser.
'use strict';

/** A server in a Web Worker of this page's, which runs .NET on WebAssembly; see worker.js. */
function workerTransport(url) {
  let worker;
  let stopped;
  let closed = false;
  const close = () => {
    if (closed) return;
    closed = true;
    worker?.terminate();
    stopped?.();
  };
  return {
    connect(onMessage, onClose) {
      stopped = onClose;
      worker = new Worker(url, { type: 'module' });
      worker.onmessage = event => onMessage(event.data);
      worker.onerror = event => {
        console.error(event.message);
        close();
      };
      return Promise.resolve();
    },
    get open() { return !closed; },
    send: message => worker.postMessage(message),
    close,
  };
}

class LspClient {
  /**
   * @param {{ connect: (onMessage: (message: string) => void, onClose: () => void) => Promise<void>,
   *           open: boolean, send: (message: string) => void, close: () => void }} transport
   * @param {{ onNotification: (method: string, params: any) => void,
   *           onRequest?: (method: string, params: any) => Promise<any> | undefined,
   *           onTraffic: (entry: object) => void,
   *           onClose: () => void }} handlers
   */
  constructor(transport, handlers) {
    this.transport = transport;
    this.handlers = handlers;
    this.nextId = 1;
    this.pending = new Map();
    this.registrations = [];
    this.closed = false;
  }

  connect() {
    return this.transport.connect(
      message => this.receive(JSON.parse(message)),
      () => {
        this.closed = true;
        for (const { reject: fail } of this.pending.values()) fail(new Error('The server stopped'));
        this.pending.clear();
        this.handlers.onClose();
      });
  }

  request(method, params) {
    if (this.closed) return Promise.reject(new Error('The server stopped'));
    const id = this.nextId++;
    const started = performance.now();
    this.send({ jsonrpc: '2.0', id, method, params });
    this.handlers.onTraffic({ direction: 'out', kind: 'request', id, method, params });
    return new Promise((resolve, reject) => this.pending.set(id, { method, started, resolve, reject }));
  }

  notify(method, params) {
    if (this.closed) return;
    this.send({ jsonrpc: '2.0', method, params });
    this.handlers.onTraffic({ direction: 'out', kind: 'notification', method, params });
  }

  close() {
    if (!this.closed && this.transport.open) {
      this.request('shutdown', null)
        .catch(() => {})
        .finally(() => {
          this.notify('exit', null);
          this.transport.close();
        });
    }
  }

  /** Sends the page's answer to a server request, once it has one. */
  answer(request, outcome, started) {
    if (this.closed) return;
    this.send({ jsonrpc: '2.0', id: request.id, ...outcome });
    this.handlers.onTraffic({ direction: 'out', kind: 'response', id: request.id, method: request.method, ms: performance.now() - started, ...outcome });
  }

  send(message) {
    this.transport.send(JSON.stringify(message));
  }

  receive(message) {
    if ('id' in message && !('method' in message)) {
      const pending = this.pending.get(message.id);
      if (!pending) return;
      this.pending.delete(message.id);
      const ms = performance.now() - pending.started;
      this.handlers.onTraffic({ direction: 'in', kind: 'response', id: message.id, method: pending.method, ms, result: message.result, error: message.error });
      if (message.error) pending.reject(new Error(message.error.message));
      else pending.resolve(message.result);
    } else if ('id' in message) {
      // A request from the server. The page answers what it can and accepts the rest.
      this.handlers.onTraffic({ direction: 'in', kind: 'request', id: message.id, method: message.method, params: message.params });
      const answer = this.handlers.onRequest?.(message.method, message.params);
      if (answer) {
        const started = performance.now();
        answer.then(
          result => this.answer(message, { result }, started),
          error => this.answer(message, { error: { code: -32603, message: error.message } }, started));
        return;
      }

      let result = null;
      if (message.method === 'client/registerCapability') {
        this.registrations.push(...(message.params?.registrations ?? []));
      } else if (message.method === 'workspace/configuration') {
        result = (message.params?.items ?? []).map(() => null);
      }
      this.send({ jsonrpc: '2.0', id: message.id, result });
    } else {
      this.handlers.onTraffic({ direction: 'in', kind: 'notification', method: message.method, params: message.params });
      this.handlers.onNotification(message.method, message.params);
    }
  }
}

/** What the page tells the server it can do. It asks for no dynamic registration, so the server says everything in its initialize result. */
const clientCapabilities = {
  textDocument: {
    synchronization: { didSave: false, willSave: false },
    publishDiagnostics: { relatedInformation: false, codeDescriptionSupport: true },
    completion: {
      completionItem: { snippetSupport: false, insertReplaceSupport: false },
      completionItemKind: { valueSet: Array.from({ length: 25 }, (_, i) => i + 1) },
      contextSupport: true,
    },
    documentSymbol: { hierarchicalDocumentSymbolSupport: true },
    definition: { linkSupport: false },
    references: {},
    semanticTokens: {
      requests: { full: true },
      tokenTypes: ['namespace', 'type', 'class', 'enum', 'interface', 'struct', 'typeParameter', 'parameter', 'variable', 'property', 'enumMember', 'event', 'function', 'method', 'macro', 'keyword', 'modifier', 'comment', 'string', 'number', 'regexp', 'operator', 'decorator', 'label'],
      tokenModifiers: ['declaration', 'definition', 'readonly', 'static', 'deprecated', 'abstract', 'async', 'modification', 'documentation', 'defaultLibrary'],
      formats: ['relative'],
      multilineTokenSupport: false,
      overlappingTokenSupport: false,
    },
  },
  window: { workDoneProgress: false },
};
