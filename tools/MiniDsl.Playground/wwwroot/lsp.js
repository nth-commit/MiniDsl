// A JSON-RPC client for one language server, over a WebSocket where each message is one
// JSON-RPC message. The playground app relays them to the server's stdin and stdout.
'use strict';

class LspClient {
  /**
   * @param {string} url The WebSocket for one server process.
   * @param {{ onNotification: (method: string, params: any) => void,
   *           onTraffic: (entry: object) => void,
   *           onClose: () => void }} handlers
   */
  constructor(url, handlers) {
    this.url = url;
    this.handlers = handlers;
    this.nextId = 1;
    this.pending = new Map();
    this.registrations = [];
    this.closed = false;
  }

  connect() {
    return new Promise((resolve, reject) => {
      const socket = new WebSocket(this.url);
      this.socket = socket;
      socket.onopen = () => resolve();
      socket.onerror = () => reject(new Error(`Can't connect to ${this.url}`));
      socket.onclose = () => {
        this.closed = true;
        for (const { reject: fail } of this.pending.values()) fail(new Error('The server stopped'));
        this.pending.clear();
        this.handlers.onClose();
      };
      socket.onmessage = event => this.receive(JSON.parse(event.data));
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
    if (!this.closed && this.socket.readyState === WebSocket.OPEN) {
      this.request('shutdown', null)
        .catch(() => {})
        .finally(() => {
          this.notify('exit', null);
          this.socket.close();
        });
    }
  }

  send(message) {
    this.socket.send(JSON.stringify(message));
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
      tokenTypes: ['namespace', 'type', 'class', 'enum', 'interface', 'struct', 'typeParameter', 'parameter', 'variable', 'property', 'enumMember', 'event', 'function', 'method', 'macro', 'keyword', 'modifier', 'comment', 'string', 'number', 'regexp', 'operator'],
      tokenModifiers: ['declaration', 'definition', 'readonly', 'static', 'deprecated', 'abstract', 'async', 'modification', 'documentation', 'defaultLibrary'],
      formats: ['relative'],
      multilineTokenSupport: false,
      overlappingTokenSupport: false,
    },
  },
  window: { workDoneProgress: false },
};
