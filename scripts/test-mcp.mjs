import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { copyFile, mkdir, mkdtemp, rm } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { createInterface } from 'node:readline';
import { once } from 'node:events';

const library = await mkdtemp(join(tmpdir(), 'voice-recorder-mcp-'));
try {
  const folder = join(library, 'demo');
  await mkdir(folder);
  await copyFile(new URL('./e2e/demo-session.json', import.meta.url), join(folder, 'session.json'));
  const server = spawn(process.argv[2], [], {
    env: { ...process.env, VOICE_RECORDER_SESSIONS_DIR: library },
    stdio: ['pipe', 'pipe', 'inherit'],
  });
  const closed = once(server, 'close');
  const timeout = setTimeout(() => server.kill(), 30000);
  const lines = createInterface({ input: server.stdout })[Symbol.asyncIterator]();
  let id = 0;
  const send = (message) => server.stdin.write(JSON.stringify({ jsonrpc: '2.0', ...message }) + '\n');
  async function request(method, params) {
    send({ id: ++id, method, params });
    while (true) {
      const line = await lines.next();
      if (line.done) throw new Error('El servidor cerró la conexión.');
      const reply = JSON.parse(line.value);
      if (reply.id === id) {
        assert.ok(!reply.error, JSON.stringify(reply.error));
        return reply.result;
      }
    }
  }
  async function call(name, args) {
    const reply = await request('tools/call', { name, arguments: args });
    assert.ok(!reply.isError, JSON.stringify(reply.content));
    return JSON.parse(reply.content[0].text);
  }
  try {
    await request('initialize', { protocolVersion: '2025-06-18', capabilities: {}, clientInfo: { name: 'smoke', version: '1' } });
    send({ method: 'notifications/initialized' });
    const tools = await request('tools/list', {});
    assert.ok(tools.tools.some(tool => tool.name === 'buscar_fragmentos'));
    const sessions = await call('buscar_sesiones', {});
    assert.equal(sessions.total, 1);
    const first = await call('buscar_fragmentos', { texto: 'PRUEBAS', limite: 1 });
    assert.equal(first.total, 3);
    assert.equal(first.siguiente, 1);
    const match = first.elementos[0];
    assert.equal(match.id_sesion, sessions.elementos[0].id);
    assert.equal(match.inicio, 16);
    const page = await call('buscar_fragmentos', { texto: 'pruebas', id_sesion: match.id_sesion, desde: 1 });
    assert.equal(page.elementos.length, 2);
    assert.equal(page.siguiente, null);
    const context = await call('leer_transcripcion', { id: match.id_sesion, desde: match.indice, limite: 1 });
    assert.equal(context.elementos[0].texto, match.texto);
    assert.equal((await call('buscar_fragmentos', { texto: 'datos ficticios' })).total, 0);
    console.log('MCP verificado con una biblioteca ficticia.');
  } finally {
    server.stdin.end();
    try { await closed; } finally { clearTimeout(timeout); }
  }
} finally {
  await rm(library, { recursive: true, force: true });
}
