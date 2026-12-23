import assert from 'node:assert/strict';
import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {existsSync} from 'node:fs';
import {mkdtemp, readFile, rm} from 'node:fs/promises';
import {createServer} from 'node:http';
import path from 'node:path';
import {setTimeout as delay} from 'node:timers/promises';
import {test} from 'node:test';
import {fileURLToPath} from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../..');
const chromePath = process.env.BROWSER_RUNTIME_TEST_CHROME ?? 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe';

test('Mermaid 13.0.0 full bundle renders offline under the unchanged adapter CSP', {
  timeout: 60000, skip: !existsSync(chromePath),
}, async () => {
  const profile = await mkdtemp(path.join(root, 'artifacts/r54-deps-mermaid-profile-'));
  const assets = path.join(root, 'src/FluentCode/Assets/OpenCode/Mermaid');
  const served = [];
  const server = createServer(async (request, response) => {
    const name = request.url === '/' ? 'index.html' : request.url.slice(1);
    if (!['index.html', 'mermaid.min.js', 'renderer.js'].includes(name)) {
      response.writeHead(404); response.end(); return;
    }
    served.push(name);
    response.setHeader('Content-Type', name.endsWith('.js') ? 'text/javascript' : 'text/html');
    response.end(await readFile(path.join(assets, name)));
  });
  server.listen(0, '127.0.0.1');
  await once(server, 'listening');
  const origin = `http://127.0.0.1:${server.address().port}`;
  const chrome = spawn(chromePath, ['--headless=new', '--remote-debugging-port=0',
    `--user-data-dir=${profile}`, '--no-first-run', '--no-default-browser-check',
    '--disable-background-networking', '--disable-component-update', '--disable-sync',
    '--disable-extensions', 'about:blank'], {windowsHide: true, stdio: 'ignore'});
  let socket;
  const pending = new Map();
  let sequence = 0;
  const requests = [];
  const violations = [];
  try {
    let port;
    for (let attempt = 0; attempt < 200; attempt++) {
      const active = path.join(profile, 'DevToolsActivePort');
      if (existsSync(active)) { port = (await readFile(active, 'utf8')).split('\n')[0]; break; }
      await delay(50);
    }
    assert.ok(port, 'isolated headless Chrome started');
    const targets = await (await fetch(`http://127.0.0.1:${port}/json/list`)).json();
    socket = new WebSocket(targets.find(target => target.type === 'page').webSocketDebuggerUrl);
    await once(socket, 'open');
    socket.addEventListener('message', event => {
      const frame = JSON.parse(event.data);
      if (frame.id) {
        const call = pending.get(frame.id);
        pending.delete(frame.id);
        if (frame.error) call.reject(new Error(JSON.stringify(frame.error)));
        else call.resolve(frame.result);
      }
      if (frame.method === 'Network.requestWillBeSent') requests.push(frame.params.request.url);
      if (frame.method === 'Log.entryAdded' && frame.params.entry.source === 'security') {
        violations.push(frame.params.entry.text);
      }
    });
    const send = (method, params = {}) => new Promise((resolve, reject) => {
      const id = ++sequence;
      pending.set(id, {resolve, reject});
      socket.send(JSON.stringify({id, method, params}));
    });
    await send('Network.enable');
    await send('Log.enable');
    await send('Page.enable');
    await send('Page.addScriptToEvaluateOnNewDocument', {source:
      'window.chrome.webview = {postMessage: value => { window.diagramResult = value; }};'});
    await send('Page.navigate', {url: origin + '/'});
    let ready = false;
    for (let attempt = 0; attempt < 200; attempt++) {
      const state = await send('Runtime.evaluate', {expression: 'typeof window.renderDiagram === "function" && typeof mermaid === "object"', returnByValue: true});
      if (state.result.value) { ready = true; break; }
      await delay(50);
    }
    assert.ok(ready, 'non-ESM bundle exposes mermaid and the existing adapter');
    for (const source of ['graph TD\nA[Offline] --> B[Diagram]', 'sequenceDiagram\nAlice->>Bob: Hello', 'classDiagram\nAnimal <|-- Duck']) {
      for (const dark of [false, true]) {
        const rendered = await send('Runtime.evaluate', {expression:
          `(async () => { await window.renderDiagram(${JSON.stringify(source)}, ${dark}, "offline"); return window.diagramResult; })()`,
        awaitPromise: true, returnByValue: true});
        assert.equal(rendered.exceptionDetails, undefined);
        assert.equal(rendered.result.value.ok, true, `${source.split('\n')[0]} / dark=${dark}`);
        assert.ok(rendered.result.value.width > 0 && rendered.result.value.width <= 2000);
        assert.ok(rendered.result.value.height > 0 && rendered.result.value.height <= 2000);
        assert.equal(Buffer.from(rendered.result.value.png, 'base64').subarray(0, 8).toString('hex'), '89504e470d0a1a0a');
      }
    }
    assert.deepEqual([...new Set(served)].sort(), ['index.html', 'mermaid.min.js', 'renderer.js']);
    assert.deepEqual(requests.filter(url => !url.startsWith(origin + '/') && !url.startsWith('blob:') && !url.startsWith('data:')), []);
    assert.deepEqual(violations, [], 'no denied CSP loads, workers or dynamic scripts');
  } finally {
    socket?.close();
    const exited = once(chrome, 'exit');
    chrome.kill();
    await exited;
    await new Promise(resolve => server.close(resolve));
    await rm(profile, {recursive: true, force: true});
  }
});
