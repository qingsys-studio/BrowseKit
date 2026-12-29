import { execFile } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { promisify } from 'node:util';

const execFileAsync = promisify(execFile);
const PROBE_TIMEOUT_MS = 800;
const CIM_TIMEOUT_MS = 15000;
const PAGE_SUMMARY_LIMIT = 3;

export function getDefaultCdpPort() {
  const parsed = Number.parseInt(String(process.env.BROWSEKIT_CDP_PORT ?? ''), 10);
  return Number.isInteger(parsed) && parsed > 0 ? parsed : 8933;
}

function parseCimJson(stdout) {
  const text = String(stdout ?? '').trim();
  if (!text) return [];
  let parsed;
  try {
    parsed = JSON.parse(text);
  } catch {
    return [];
  }
  if (parsed == null) return [];
  if (Array.isArray(parsed)) return parsed;
  return [parsed];
}

async function listWindowsCdpProcesses() {
  const command = [
    '[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false',
    '$OutputEncoding = [Console]::OutputEncoding',
    "Get-CimInstance -ClassName Win32_Process | Where-Object { $_.CommandLine -and ($_.CommandLine -match '--remote-debugging-port=(\\d+)') } | ForEach-Object { $port = [int]([regex]::Match($_.CommandLine, '--remote-debugging-port=(\\d+)').Groups[1].Value); [pscustomobject]@{ pid = $_.ProcessId; processName = $_.Name; port = $port; commandLine = $_.CommandLine } } | ConvertTo-Json -Compress",
  ].join('; ');

  const { stdout } = await execFileAsync(
    'powershell.exe',
    ['-NoProfile', '-Command', command],
    {
      windowsHide: true,
      timeout: CIM_TIMEOUT_MS,
      maxBuffer: 10 * 1024 * 1024,
      encoding: 'utf8',
    },
  );

  const mains = [];
  for (const row of parseCimJson(stdout)) {
    const port = Number.parseInt(String(row?.port ?? ''), 10);
    const pid = Number.parseInt(String(row?.pid ?? ''), 10);
    const commandLine = String(row?.commandLine ?? '');
    if (!Number.isInteger(port) || port < 0 || !Number.isInteger(pid) || pid <= 0) continue;
    if (/(?:^|\s)--type=/.test(commandLine)) continue;
    mains.push({
      pid,
      processName: String(row.processName ?? ''),
      port,
      commandLine,
    });
  }

  const resolved = [];
  for (const entry of mains) {
    const ports = entry.port > 0 ? [entry.port] : await resolveDynamicCdpPorts(entry);
    for (const port of ports) {
      resolved.push({
        pid: entry.pid,
        processName: entry.processName,
        port,
      });
    }
  }

  const byPort = new Map();
  for (const entry of resolved) {
    if (!Number.isInteger(entry.port) || entry.port <= 0) continue;
    if (byPort.has(entry.port)) continue;
    byPort.set(entry.port, entry);
  }
  return [...byPort.values()].sort((a, b) => a.port - b.port);
}

function extractUserDataDir(commandLine) {
  const match = String(commandLine ?? '').match(/--user-data-dir=(?:"([^"]+)"|(\S+))/i);
  return match ? (match[1] || match[2] || '') : '';
}

async function readDevToolsActivePort(userDataDir) {
  if (!userDataDir) return null;
  try {
    const text = await readFile(path.join(userDataDir, 'DevToolsActivePort'), 'utf8');
    const port = Number.parseInt(String(text).split(/\r?\n/)[0] ?? '', 10);
    return Number.isInteger(port) && port > 0 ? port : null;
  } catch {
    return null;
  }
}

async function listListenPortsForPid(pid) {
  const command = [
    '[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false',
    `Get-NetTCPConnection -State Listen -OwningProcess ${pid} -ErrorAction SilentlyContinue | Select-Object -ExpandProperty LocalPort | ConvertTo-Json -Compress`,
  ].join('; ');
  try {
    const { stdout } = await execFileAsync(
      'powershell.exe',
      ['-NoProfile', '-Command', command],
      {
        windowsHide: true,
        timeout: CIM_TIMEOUT_MS,
        maxBuffer: 1024 * 1024,
        encoding: 'utf8',
      },
    );
    const parsed = parseCimJson(stdout);
    const ports = [];
    for (const item of parsed) {
      const port = Number.parseInt(String(item), 10);
      if (Number.isInteger(port) && port > 0) ports.push(port);
    }
    return [...new Set(ports)];
  } catch {
    return [];
  }
}

async function looksLikeCdp(port) {
  try {
    const version = await fetchJson(`http://127.0.0.1:${port}/json/version`, PROBE_TIMEOUT_MS);
    return Boolean(version && (version.webSocketDebuggerUrl || version.Browser || version.browser));
  } catch {
    return false;
  }
}

async function resolveDynamicCdpPorts(entry) {
  const fromFile = await readDevToolsActivePort(extractUserDataDir(entry.commandLine));
  if (fromFile) return [fromFile];

  const listenPorts = await listListenPortsForPid(entry.pid);
  const matched = [];
  for (const port of listenPorts) {
    if (await looksLikeCdp(port)) matched.push(port);
  }
  return matched;
}

async function fetchJson(url, timeoutMs) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    const response = await fetch(url, { signal: controller.signal });
    if (!response.ok) {
      throw new Error(`HTTP ${response.status}`);
    }
    return await response.json();
  } finally {
    clearTimeout(timer);
  }
}

function summarizePages(targets) {
  if (!Array.isArray(targets)) return [];
  return targets
    .filter((item) => item && item.type === 'page')
    .slice(0, PAGE_SUMMARY_LIMIT)
    .map((item) => ({
      title: String(item.title ?? ''),
      url: String(item.url ?? ''),
    }));
}

async function probePort(entry, defaultPort) {
  try {
    const targets = await fetchJson(`http://127.0.0.1:${entry.port}/json/list`, PROBE_TIMEOUT_MS);
    const pages = summarizePages(targets);
    return {
      pid: entry.pid,
      processName: entry.processName,
      port: entry.port,
      isDefault: entry.port === defaultPort,
      pages,
      summary: pages.map((page) => page.title || page.url || '(untitled)').join(' | '),
    };
  } catch {
    return null;
  }
}

export async function scanCdpBrowsers() {
  const defaultPort = getDefaultCdpPort();
  let processes = [];
  try {
    if (process.platform === 'win32') {
      processes = await listWindowsCdpProcesses();
    }
  } catch {
    processes = [];
  }

  const probed = await Promise.all(processes.map((entry) => probePort(entry, defaultPort)));
  return probed.filter(Boolean);
}

function redactUrl(url) {
  try {
    const parsed = new URL(url);
    return `${parsed.origin}${parsed.pathname}`;
  } catch {
    return url ? '[invalid-url]' : '';
  }
}

function isDirectRun() {
  const entry = process.argv[1];
  if (!entry) return false;
  try {
    return import.meta.url === pathToFileURL(entry).href;
  } catch {
    return false;
  }
}

if (isDirectRun()) {
  const browsers = await scanCdpBrowsers();
  const redacted = browsers.map((item) => ({
    pid: item.pid,
    processName: item.processName,
    port: item.port,
    isDefault: item.isDefault,
    pages: item.pages.map((page) => ({
      title: page.title,
      url: redactUrl(page.url),
    })),
    summary: item.summary,
  }));
  process.stdout.write(`${JSON.stringify({ count: redacted.length, browsers: redacted }, null, 2)}\n`);
}
