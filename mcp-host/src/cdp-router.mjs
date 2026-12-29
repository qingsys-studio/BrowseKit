import { randomUUID } from 'node:crypto';
import http from 'node:http';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js';
import { Server } from '@modelcontextprotocol/sdk/server/index.js';
import { SSEServerTransport } from '@modelcontextprotocol/sdk/server/sse.js';
import { StreamableHTTPServerTransport } from '@modelcontextprotocol/sdk/server/streamableHttp.js';
import {
  CallToolRequestSchema,
  ListToolsRequestSchema,
} from '@modelcontextprotocol/sdk/types.js';
import { getDefaultCdpPort, scanCdpBrowsers } from './browser-scanner.mjs';

const HOST_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const PLAYWRIGHT_MCP_CLI = path.join(HOST_ROOT, 'node_modules', '@playwright', 'mcp', 'cli.js');
const BIND_HOST = '127.0.0.1';
const PROBE_TIMEOUT_MS = 800;
const IDLE_MS = 30 * 60 * 1000;
const IDLE_SWEEP_MS = 60 * 1000;
const CDP_PORT_FIELD = {
  type: 'integer',
  description: '目标浏览器的 CDP 调试端口（通过 browser_list_targets 获取）；不传则默认使用内置浏览器端口',
};

/** @type {Map<number, { client: import('@modelcontextprotocol/sdk/client/index.js').Client, transport: StdioClientTransport, lastUsedAt: number }>} */
const workers = new Map();
/** @type {Map<number, Promise<any>>} */
const workerLocks = new Map();
/** @type {Map<string, SSEServerTransport>} */
const sseSessions = new Map();
/** @type {Map<string, { transport: StreamableHTTPServerTransport }>} */
const streamableSessions = new Map();

let cachedPlaywrightTools = null;
let schemaClient = null;
let schemaTransport = null;
let idleTimer = null;
let shuttingDown = false;
let httpServer = null;

function parseListenPort(argv) {
  let port = Number.parseInt(String(process.env.BROWSEKIT_MCP_PORT ?? ''), 10);
  if (!Number.isInteger(port) || port <= 0) port = 8931;
  for (let i = 0; i < argv.length; i += 1) {
    if (argv[i] === '--port' && argv[i + 1]) {
      const override = Number.parseInt(String(argv[i + 1]), 10);
      if (Number.isInteger(override) && override > 0) port = override;
      i += 1;
    }
  }
  return port;
}

function allowedHostsFor(port) {
  return new Set([
    `localhost:${port}`,
    `127.0.0.1:${port}`,
    `[::1]:${port}`,
    'localhost',
    '127.0.0.1',
    'host.docker.internal',
    `host.docker.internal:${port}`,
  ]);
}

function offlineError(port) {
  return `目标浏览器端口 ${port} 未响应或已关闭，请先调用 browser_list_targets 重新选择可用浏览器。`;
}

function toolError(text) {
  return {
    content: [{ type: 'text', text }],
    isError: true,
  };
}

async function fetchJson(url, timeoutMs) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    const response = await fetch(url, { signal: controller.signal });
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    return await response.json();
  } finally {
    clearTimeout(timer);
  }
}

async function probeCdpPort(port) {
  try {
    await fetchJson(`http://127.0.0.1:${port}/json/version`, PROBE_TIMEOUT_MS);
    return true;
  } catch {
    return false;
  }
}

function resolveCdpPort(raw) {
  if (raw === undefined || raw === null || raw === '') return getDefaultCdpPort();
  const parsed = Number.parseInt(String(raw), 10);
  if (!Number.isInteger(parsed) || parsed <= 0) return getDefaultCdpPort();
  return parsed;
}

function injectCdpPort(tool) {
  const inputSchema = tool?.inputSchema && typeof tool.inputSchema === 'object'
    ? { ...tool.inputSchema }
    : { type: 'object', properties: {} };
  const properties = inputSchema.properties && typeof inputSchema.properties === 'object'
    ? { ...inputSchema.properties }
    : {};
  properties.cdp_port = { ...CDP_PORT_FIELD };
  return {
    ...tool,
    inputSchema: {
      ...inputSchema,
      type: inputSchema.type || 'object',
      properties,
    },
  };
}

function listTargetsTool() {
  return {
    name: 'browser_list_targets',
    description: '列出本机当前可通过 CDP 调试端口访问的浏览器。返回端口、进程名、是否默认浏览器，以及前几个标签页标题与地址。后续 Playwright 工具可通过可选参数 cdp_port 选择目标浏览器。',
    inputSchema: {
      type: 'object',
      properties: {},
    },
  };
}

async function closeWorkerEntry(entry) {
  if (!entry) return;
  try {
    await entry.client.close();
  } catch {
    // ignore
  }
  try {
    await entry.transport.close();
  } catch {
    // ignore
  }
}

async function dropWorker(port) {
  const entry = workers.get(port);
  workers.delete(port);
  await closeWorkerEntry(entry);
}

async function spawnPlaywrightStdio(extraArgs = []) {
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [PLAYWRIGHT_MCP_CLI, ...extraArgs],
    cwd: HOST_ROOT,
    stderr: 'pipe',
  });
  const client = new Client({ name: 'browsekit-cdp-router', version: '1.0.0' });
  await client.connect(transport);
  return { client, transport, lastUsedAt: Date.now() };
}

async function ensureSchemaTools() {
  if (cachedPlaywrightTools) return cachedPlaywrightTools;
  if (!schemaClient) {
    const spawned = await spawnPlaywrightStdio([]);
    schemaClient = spawned.client;
    schemaTransport = spawned.transport;
  }
  const listed = await schemaClient.listTools();
  cachedPlaywrightTools = Array.isArray(listed?.tools) ? listed.tools.map(injectCdpPort) : [];
  return cachedPlaywrightTools;
}

async function createWorker(port) {
  const spawned = await spawnPlaywrightStdio(['--cdp-endpoint', `http://127.0.0.1:${port}`]);
  spawned.transport.onclose = () => {
    const current = workers.get(port);
    if (current && current.transport === spawned.transport) {
      workers.delete(port);
    }
  };
  workers.set(port, spawned);
  return spawned;
}

async function getWorker(port) {
  const online = await probeCdpPort(port);
  if (!online) {
    await dropWorker(port);
    const error = new Error(offlineError(port));
    error.code = 'CDP_OFFLINE';
    throw error;
  }

  const existing = workers.get(port);
  if (existing) {
    existing.lastUsedAt = Date.now();
    return existing;
  }

  if (workerLocks.has(port)) {
    return workerLocks.get(port);
  }

  const pending = createWorker(port).finally(() => {
    workerLocks.delete(port);
  });
  workerLocks.set(port, pending);
  return pending;
}

async function listAggregatedTools() {
  const playwrightTools = await ensureSchemaTools();
  return [listTargetsTool(), ...playwrightTools];
}

async function callBrowserListTargets() {
  const browsers = await scanCdpBrowsers();
  const payload = {
    defaultPort: getDefaultCdpPort(),
    count: browsers.length,
    browsers,
  };
  const lines = browsers.length
    ? browsers.map((item) => {
      const mark = item.isDefault ? ' [default]' : '';
      const pages = item.summary || '(no page)';
      return `- port ${item.port}${mark} pid=${item.pid} process=${item.processName} pages=${pages}`;
    })
    : ['(no CDP browser responded)'];
  return {
    content: [
      { type: 'text', text: `${lines.join('\n')}\n\n${JSON.stringify(payload, null, 2)}` },
    ],
  };
}

async function forwardToolCall(name, rawArgs) {
  const args = rawArgs && typeof rawArgs === 'object' ? { ...rawArgs } : {};
  const port = resolveCdpPort(args.cdp_port);
  delete args.cdp_port;

  let worker;
  try {
    worker = await getWorker(port);
  } catch (error) {
    return toolError(error?.message || offlineError(port));
  }

  worker.lastUsedAt = Date.now();
  try {
    return await worker.client.callTool({ name, arguments: args });
  } catch (error) {
    await dropWorker(port);
    return toolError(String(error?.message || error));
  }
}

function createRouterServer() {
  const server = new Server(
    { name: 'BrowseKit CDP Router', version: '1.0.0' },
    { capabilities: { tools: { listChanged: false } } },
  );

  server.setRequestHandler(ListToolsRequestSchema, async () => ({
    tools: await listAggregatedTools(),
  }));

  server.setRequestHandler(CallToolRequestSchema, async (request) => {
    const name = request.params?.name;
    const args = request.params?.arguments ?? {};
    if (name === 'browser_list_targets') {
      try {
        return await callBrowserListTargets();
      } catch (error) {
        return toolError(String(error?.message || error));
      }
    }
    return forwardToolCall(name, args);
  });

  return server;
}

async function handleSse(req, res, url) {
  if (req.method === 'POST') {
    const sessionId = url.searchParams.get('sessionId');
    if (!sessionId) {
      res.statusCode = 400;
      res.end('Missing sessionId');
      return;
    }
    const transport = sseSessions.get(sessionId);
    if (!transport) {
      res.statusCode = 404;
      res.end('Session not found');
      return;
    }
    await transport.handlePostMessage(req, res);
    return;
  }

  if (req.method === 'GET') {
    const transport = new SSEServerTransport('/sse', res);
    sseSessions.set(transport.sessionId, transport);
    const server = createRouterServer();
    await server.connect(transport);
    res.on('close', () => {
      sseSessions.delete(transport.sessionId);
    });
    return;
  }

  res.statusCode = 405;
  res.end('Method not allowed');
}

async function handleStreamable(req, res) {
  const sessionId = req.headers['mcp-session-id'];
  if (sessionId) {
    const sessionInfo = streamableSessions.get(String(sessionId));
    if (!sessionInfo) {
      res.statusCode = 404;
      res.end('Session not found');
      return;
    }
    await sessionInfo.transport.handleRequest(req, res);
    return;
  }

  if (req.method === 'POST') {
    const transport = new StreamableHTTPServerTransport({
      sessionIdGenerator: () => randomUUID(),
      onsessioninitialized: async (newSessionId) => {
        streamableSessions.set(newSessionId, { transport });
        const server = createRouterServer();
        await server.connect(transport);
      },
    });
    transport.onclose = () => {
      if (transport.sessionId) streamableSessions.delete(transport.sessionId);
    };
    await transport.handleRequest(req, res);
    return;
  }

  res.statusCode = 400;
  res.end('Invalid request');
}

async function sweepIdleWorkers() {
  const now = Date.now();
  const stale = [];
  for (const [port, entry] of workers.entries()) {
    if (now - entry.lastUsedAt > IDLE_MS) stale.push(port);
  }
  await Promise.all(stale.map((port) => dropWorker(port)));
}

async function shutdown(signal) {
  if (shuttingDown) return;
  shuttingDown = true;
  if (idleTimer) {
    clearInterval(idleTimer);
    idleTimer = null;
  }
  const ports = [...workers.keys()];
  await Promise.all(ports.map((port) => dropWorker(port)));
  if (schemaClient || schemaTransport) {
    await closeWorkerEntry({ client: schemaClient, transport: schemaTransport });
    schemaClient = null;
    schemaTransport = null;
  }
  for (const transport of sseSessions.values()) {
    try { await transport.close(); } catch { /* ignore */ }
  }
  sseSessions.clear();
  for (const session of streamableSessions.values()) {
    try { await session.transport.close(); } catch { /* ignore */ }
  }
  streamableSessions.clear();
  if (httpServer) {
    await new Promise((resolve) => httpServer.close(() => resolve()));
  }
  if (signal) {
    process.exit(0);
  }
}

async function main() {
  const port = parseListenPort(process.argv.slice(2));
  const allowedHosts = allowedHostsFor(port);

  await ensureSchemaTools();

  httpServer = http.createServer(async (req, res) => {
    try {
      const host = req.headers.host?.toLowerCase();
      if (host && !allowedHosts.has(host)) {
        res.statusCode = 403;
        res.end(`Access is only allowed at ${[...allowedHosts].join(', ')}`);
        return;
      }
      const url = new URL(`http://localhost${req.url}`);
      if (url.pathname.startsWith('/sse')) {
        await handleSse(req, res, url);
        return;
      }
      await handleStreamable(req, res);
    } catch (error) {
      if (!res.headersSent) {
        res.statusCode = 500;
        res.end(String(error?.message || error));
      }
    }
  });

  await new Promise((resolve, reject) => {
    httpServer.once('error', reject);
    httpServer.listen(port, BIND_HOST, () => resolve());
  });

  idleTimer = setInterval(() => {
    void sweepIdleWorkers();
  }, IDLE_SWEEP_MS);
  idleTimer.unref?.();

  const listenUrl = `http://${BIND_HOST}:${port}`;
  process.stderr.write([
    `Listening on ${listenUrl}`,
    'Put this in your client config:',
    JSON.stringify({ mcpServers: { playwright: { url: `${listenUrl}/mcp` } } }, null, 2),
    'For legacy SSE transport support, you can use the /sse endpoint instead.',
  ].join('\n') + '\n');
}

process.on('SIGINT', () => { void shutdown('SIGINT'); });
process.on('SIGTERM', () => { void shutdown('SIGTERM'); });

main().catch((error) => {
  process.stderr.write(`${String(error?.stack || error)}\n`);
  process.exit(1);
});
