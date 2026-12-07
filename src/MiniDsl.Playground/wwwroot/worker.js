// A Web Worker that runs the playground's language server in .NET on WebAssembly. The page posts
// it each LSP message as a string, and it posts back each of the server's. It lives in
// _content/MiniDsl.Playground/, two folders below the runtime's _framework/.
import { dotnet } from '../../_framework/dotnet.js';

const waiting = [];
let receive = message => waiting.push(message);
self.onmessage = event => receive(event.data);

try {
  const runtime = await dotnet.create();
  runtime.setModuleImports('playground', { post: message => self.postMessage(message) });
  // The playground's Main names its language with PlaygroundHost.Use.
  await runtime.runMain();
  const exports = await runtime.getAssemblyExports('MiniDsl.Playground');
  const host = exports.MiniDsl.Playground.PlaygroundHost;
  host.Start();
  receive = message => host.Receive(message);
  waiting.splice(0).forEach(receive);
} catch (error) {
  // The page sees the error as the worker's; a message names it in the traffic log too.
  console.error(error);
  self.postMessage(JSON.stringify({ jsonrpc: '2.0', method: 'window/logMessage', params: { type: 1, message: `The server didn't start: ${error.message}` } }));
  throw error;
}
