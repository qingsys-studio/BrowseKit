# 018-BrowseKit 技术架构与组装说明

> **文档定位**：本文件是 `018-BrowseKit` 的单一事实源，记录组件构成、通信链路、沙箱边界与运维基线。  
> **存放位置**：仓库根目录 `018_browsekit.md`。它位于容器沙箱 `/workspace` 之外。  
> **最后更新**：2026-12-04  
> **当前版本**：v1.0.3

简要入口、端口表和测试命令见仓库根目录 `README.md`。

---

## 1. 项目定位与核心目标

`018-BrowseKit` 运行在 Windows 11 上，由宿主机 PowerShell 脚本和 Docker 编排组成，提供 AI 浏览器自动化与文档处理设施，用于政采/军采机会筛查、多平台招投标信息获取及日常工程资料收集。

核心设计原则：

1. **独立网页控制台**：使用 Open WebUI 操作。Phase 4 仍待把该控制台接入 `015-FamilyOS` 的统一入口；托盘目前会打开端口 `7580` 上的控制台页面。
2. **复用真实登录态**：由人工在专用 Chrome 中登录并保留会话。自动化层通过 CDP 接管页面，不触碰密码，不做反爬对抗。
3. **长任务可续跑**：任务状态写入工作区 Markdown 账本。
4. **沙箱与业务红线**：模型只读写对应环境映射进容器的 `/workspace`。报名、投标、付款等外部写入动作不在自动化范围内。

---

## 2. 系统组件清单

| 层级 | 组件 | 运行位置 / 镜像 | 监听 | 职责 |
| :--- | :--- | :--- | :--- | :--- |
| 网页控制台 | Open WebUI（`browsekit-webui`） | `ghcr.io/open-webui/open-webui:main@sha256:d6c085678f7e3f474aa2a92ac9831cb68759dcfd951de250ebbb37dac5cd0255` | 生产 `127.0.0.1:3000` → 容器 `8080` | 对话、助手、工具调用。自助注册由 `ENABLE_SIGNUP` 决定，示例值为 `true`。 |
| 推理 | DeepSeek 兼容接口上的预设「政采筛查浏览器助手」 | `OPENAI_API_BASE_URLS` 所指的 HTTPS 接口 | 出站 HTTPS | 页面理解、筛查与工具编排。预设使用原生函数调用，Temperature `0.2`。 |
| 浏览器执行层 | 专用 Chrome + `@playwright/mcp` `0.0.86` | Windows 11 宿主机，PowerShell 5.1 | CDP `8933`；MCP `127.0.0.1:8931` | 独立用户目录保存登录态，下载落到工作区 `inbox/`。MCP 以 `--cdp-endpoint` 附着，并带 `--output-max-size`。 |
| 文件与解析 | `browsekit-tools` | 基于 `ghcr.io/open-webui/mcpo:main@sha256:1e82c9555c19e50b80745705f32b47a2647589f35279527b5118ecd3a71bd467` 构建 | 生产 `127.0.0.1:8932` → 容器 `8000` | Bearer `MCPO_API_KEY`。`/filesystem` 与 `/markitdown`。 |
| 任务账本 | 工作区卷 | 宿主机工作区映射为容器 `/workspace` | 本地卷 | 模板、收件箱、按任务归档的报告与采购文件。 |

镜像标签：

| 编排 | 工具镜像标签 |
| :--- | :--- |
| `docker/docker-compose.yml` | `browsekit-tools:local` |
| `docker/docker-compose.dev.yml` | `browsekit-tools:dev` |
| `docker/docker-compose.prod.yml` | `browsekit-tools:__BROWSEKIT_VERSION__`（打包时替换为版本号） |

开发容器名为 `browsekit-webui-dev`、`browsekit-tools-dev`，网络为 `browsekit-net-dev`。生产容器名为 `browsekit-webui`、`browsekit-tools`，网络为 `browsekit-net`。

`browsekit-tools:dev` 中实测的无头 LibreOffice 为 `7.4.7.2`。

---

## 3. 工具镜像与 MCP 契约

`docker/tools/Dockerfile` 在上述 mcpo 摘要之上安装无头 LibreOffice，并预装依赖，容器启动时不再为这些组件联网拉取：

| 组件 | 锁定版本 | 容器内位置 |
| :--- | :--- | :--- |
| `mcp` | `1.30.0` | `/opt/doc-mcp-venv` |
| `markitdown[docx,pdf,xlsx,pptx]` | `0.1.9` | 同上 |
| `python-docx` | `1.2.0` | 同上 |
| `@modelcontextprotocol/server-filesystem` | `1.0.0` | 全局命令 `mcp-server-filesystem` |

`docker/mcpo-config.json`：

- `filesystem`：`mcp-server-filesystem /workspace`
- `markitdown`：`/opt/doc-mcp-venv/bin/python /opt/doc-mcp/server.py`

`server.py` 通过 `mcp.server.fastmcp.FastMCP` 暴露两个工具：

| 工具 | 签名 | 行为 |
| :--- | :--- | :--- |
| `convert_to_markdown` | `(uri: str) -> str` | 把 `/workspace` 内的文档转为 Markdown。`.docx`、`.pdf`、`.xlsx`、`.pptx`、`.html` 等直接交给 MarkItDown。`.doc`、`.rtf`、`.wps`、`.xls` 等先在隔离临时目录用 `soffice --headless` 转换，超时 90 秒，用完删除临时目录与 profile。直接转换失败时按后缀再兜底一次 LibreOffice。源文件只读。 |
| `markdown_to_docx` | `(md_path: str, docx_path: str = "") -> str` | 把 `/workspace` 内的 `.md` / `.markdown` 渲染为 Word。`docx_path` 为空时，输出与源文件同目录、同名的 `.docx`。 |

路径校验使用 `os.path.realpath` 之后的 `Path.relative_to(/workspace)`：

- `/workspace` 内的普通文件放行；
- `../` 目录穿越拒绝；
- `/workspace-evil/...` 这类前缀相邻路径拒绝；
- 指向 `/workspace` 外部的符号链接在 `realpath` 之后拒绝；
- `file://` 的 netloc 只允许空或 `localhost`。

输出路径走 `_resolve_output_path(docx_path, src)`，同样必须落在 `/workspace` 内，且不能与源文件相同。

宿主机 Playwright MCP：

- 锁定 `@playwright/mcp` `0.0.86`（随包的 `playwright` 为 `1.66.0-alpha-2026-11-18`）。
- CLI 为 `mcp-host/node_modules/@playwright/mcp/cli.js`。
- 端口已占用时，先探测再决定是否跳过启动。`GET /sse` 返回 HTTP 200 且 `Content-Type` 含 `text/event-stream`，或 `POST /mcp` 的 `initialize` 返回 HTTP 200，才视为已有可用实例。
- 启动参数包含 `--output-max-size`。取值顺序：`BROWSEKIT_MCP_OUTPUT_MAX_SIZE`，空白时 `PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE`；须为大于 0 的整数，否则 `52428800`（50 MiB）。
- Open WebUI 中登记的浏览器工具地址是 `http://host.docker.internal:8931/mcp`。

---

## 4. 组装与一次筛标链路

```text
[浏览器访问 Open WebUI :3000]
              │
              ▼
┌──────────────────────────────────────────────────────────┐
│ Docker 网络 browsekit-net                                │
│                                                          │
│  browsekit-webui ── OpenAPI + Bearer ── browsekit-tools  │
│       │                              /filesystem         │
│       │                              /markitdown         │
│       ▼                                      │           │
│  模型 HTTPS 出站                              │ /workspace │
└───────┼──────────────────────────────────────┼───────────┘
        │ host.docker.internal:8931/mcp        │
        ▼                                      ▼
┌──────────────────────────────────────────────────────────┐
│ Windows 11                                               │
│  @playwright/mcp 127.0.0.1:8931 ── CDP :8933 ── Chrome   │
│  工作区 inbox / templates / tasks                         │
└──────────────────────────────────────────────────────────┘
```

1. 人工在专用 Chrome 中打开并登录目标站点，停在列表页。
2. 在 Open WebUI 选中「政采筛查浏览器助手」。模型经 `/filesystem` 读取模板，在 `/workspace/tasks/YYYY-MM-DD_站点_主题/` 下准备 `GOAL.md`、`PROGRESS.md`、`REPORT.md` 与 `files/`。
3. 模型经 `host.docker.internal:8931/mcp` 读取页面快照，按条件初筛，并更新 `PROGRESS.md`。
4. 下载附件落入宿主机工作区 `inbox/`。模型经 `/filesystem` 确认 `/workspace/inbox/` 中没有未完成的临时文件。
5. 模型把路径交给 `/markitdown` 的 `convert_to_markdown`。需要交回 Word 时使用 `markdown_to_docx`。
6. 保留或待确认的项目在 `files/` 下分目录归档，并生成 `REPORT.md`。

---

## 5. 目录结构

```text
<REPO_ROOT>/
├─ README.md
├─ 018_browsekit.md
├─ 01_提交GitHub.bat
├─ 02_打包安装包.bat
├─ dist/                      # 安装包输出，不入库
├─ templates/                 # GOAL.md、PROGRESS.md、REPORT.md；可入库
├─ mcp-host/                  # @playwright/mcp 0.0.86 与 npm test
├─ scripts/
│  ├─ Dev-BrowseKit.ps1
│  ├─ Start-BrowseKitAll.ps1
│  ├─ Stop-BrowseKitAll.ps1
│  ├─ Start-AIChrome.ps1
│  ├─ Start-PlaywrightMcp.ps1
│  ├─ Stop-BrowseKitHost.ps1
│  ├─ Slot-BrowseKit.ps1
│  ├─ slot.bat
│  ├─ BrowseKit.Common.ps1
│  ├─ dev/                    # git-publish.ps1、make-setup.ps1
│  ├─ release/                # 版本解析与打包；runtime/ 含历史发布脚本
│  └─ prod/                   # 生产启停、托盘与桌面辅助
└─ docker/
   ├─ .env.example
   ├─ docker-compose.yml
   ├─ docker-compose.dev.yml
   ├─ docker-compose.prod.yml
   ├─ mcpo-config.json
   └─ tools/
      ├─ Dockerfile
      ├─ server.py
      └─ tests/test_server.py

运行时目录不入库：
  chrome-profile/  chrome-profile-dev/  chrome-profile-slotN/
  workspace/       workspace-dev/       workspace-slotN/
  .run/            .run-dev/             .run-slotN/
```

生产数据位于 `<PROD_ROOT>/data/`，其中包括 `chrome-profile`、`workspace`、`.env` 与 `.run`。开发目录中的同名运行时目录只服务本机开发与槽位，不打进 Release。可入库模板在根目录 `templates/`，打包后进入发布物的 `workspace-templates/`。

`<PROD_ROOT>/current.txt` 只记录当前版本号。`<PROD_ROOT>/current` 是指向该版本目录的 NTFS 目录联接点，桌面稳定入口是 `<PROD_ROOT>\current\app\BrowseKit.App.exe`。发布时若发现同名普通目录或普通文件，会中止且不删除它。

---

## 6. 端口与环境隔离

| 环境 | WebUI | MCP | MCPO | Chrome CDP | 配置目录 | 工作区 | 状态目录 |
| :--- | ---: | ---: | ---: | ---: | :--- | :--- | :--- |
| 生产 / 槽位 1 | 3000 | 8931 | 8932 | 8933 | `<PROD_ROOT>/data/chrome-profile` | `<PROD_ROOT>/data/workspace` | `<PROD_ROOT>/data/.run` |
| 开发（各 +10） | 3010 | 8941 | 8942 | 8943 | `chrome-profile-dev/` | `workspace-dev/` | `.run-dev/` |
| 槽位 2 | — | 8962 | — | 8952 | `chrome-profile-slot2/` | `workspace-slot2/` | `.run-slot2/` |
| 槽位 3 | — | 8963 | — | 8953 | `chrome-profile-slot3/` | `workspace-slot3/` | `.run-slot3/` |
| 槽位 N（4–9） | — | 8960+N | — | 8950+N | `chrome-profile-slotN/` | `workspace-slotN/` | `.run-slotN/` |
| 托盘控制台 | — | — | — | — | 默认打开的页面端口为 `7580` | — | — |

槽位 N≥2 不启动第二套 Open WebUI 或 MCPO，也不随生产部署自动拉起。`scripts/slot.bat start 1` 不改动生产 Chrome。槽位启动后打印该槽的 MCP 地址，供需要时另行登记。

| 维度 | 落点 |
| :--- | :--- |
| 网络 | WebUI、MCP、MCPO 绑定 `127.0.0.1`。容器通过 `host.docker.internal` 访问宿主机 MCP。 |
| 账号 | `ENABLE_SIGNUP` 与 `docker/.env.example` 一致，示例为 `true`，用于创建本地管理员；建号后建议改为 `false`。`browsekit-tools` 要求 `Bearer MCPO_API_KEY`。 |
| 文件 | 工具容器只挂载对应工作区和只读 `mcpo-config.json`。不挂载 `.env`、仓库根或 `chrome-profile`。`server.py` 用 `realpath` 拒绝越界、前缀混淆和外部符号链接。 |
| 浏览器 | 专用 Chrome 使用独立 `--user-data-dir`。可执行文件优先取已存在的 `BROWSEKIT_CHROME_EXE`，否则查找标准安装位置下的 `Google\Chrome\Application\chrome.exe`。 |
| 业务 | 助手提示词禁止自动化点击报名、提交、投标、付款、修改账号。遇到登录墙或验证码时停在原地，交给人工。 |

---

## 7. Open WebUI 基线

### 7.1 模型连接

- 地址来自 `OPENAI_API_BASE_URLS`。示例文件写的是 DeepSeek 兼容接口。
- 认证为 Bearer，密钥放在 `OPENAI_API_KEYS`。
- 基础模型使用具备视觉能力的 DeepSeek 模型。

### 7.2 外部工具

| 名称 | 类型 | URL | 认证 |
| :--- | :--- | :--- | :--- |
| 工作区文件 | OpenAPI | `http://browsekit-tools:8000/filesystem` | Bearer (`MCPO_API_KEY`) |
| 文档解析 | OpenAPI | `http://browsekit-tools:8000/markitdown` | Bearer (`MCPO_API_KEY`) |
| 浏览器控制 | MCP | `http://host.docker.internal:8931/mcp` | 无 |

### 7.3 助手预设

- 名称：`政采筛查浏览器助手`
- 模型 ID：`procurement-assistant`
- 工具：工作区文件、文档解析、浏览器控制
- 函数调用：原生模式（Native）
- Temperature：`0.2`

轮换 `MCPO_API_KEY` 时，更新对应环境的 `.env`，重新创建工具容器，再在 Open WebUI 的扩展功能里同步 `filesystem` 与 `markitdown` 两条 Bearer。

---

## 8. 启动、槽位与发布

### 8.1 三个批处理

| 顺序 | 入口 | 调用 | 作用 |
| :--- | :--- | :--- | :--- |
| 1 | 仓库根 `01_提交GitHub.bat` | `scripts/dev/git-publish.ps1` | 检查敏感文件后提交并推送。显示已有最新版本和建议下一版本。不打包安装程序，不发布生产。 |
| 2 | 仓库根 `02_打包安装包.bat` | `scripts/dev/make-setup.ps1` | 只接受已推送且工作区干净的修订。读取已有 Release 与生产版本号，补丁加一，允许手动输入版本号，生成 `dist\BrowseKit-Setup-vX.Y.Z.exe`。 |
| 3 | `dist\BrowseKit-Setup-vX.Y.Z.exe` | `desktop/BrowseKit.Setup` | 双击安装到 `<PROD_ROOT>`：检查 Docker、Node.js、Chrome 与 .NET 10 桌面运行时，写入新版本目录，保留 `data`，切换 `current` 联接点，并创建桌面与开始菜单快捷方式。 |

生产日常入口是安装后的桌面快捷方式 `BrowseKit`，或 `<PROD_ROOT>\current\app\BrowseKit.App.exe`，参数可加 `--auto-start`。应急停止运行 `<PROD_ROOT>\current\scripts\Stop-BrowseKit.ps1`。若生产根目录还留着历史 `启动BrowseKit.bat` 或 `停止BrowseKit.bat`，由人工删除；安装程序不会删除它们。

`make-release.ps1`、`package-release.ps1`、`resolve-release-version.ps1` 与 `publish-prod.ps1` 解析根目录的顺序相同：非空参数，然后 `BROWSEKIT_RELEASE_ROOT` 或 `BROWSEKIT_PROD_ROOT`，最后才是内置默认位置。默认位置在文档中写成 `<RELEASE_ROOT>` 与 `<PROD_ROOT>`。

本机开发直接运行 `scripts/Dev-BrowseKit.ps1`。本机一键启动是 `scripts/Start-BrowseKitAll.ps1`。

### 8.2 槽位命令

```bat
scripts\slot.bat start 2
scripts\slot.bat stop 2
scripts\slot.bat status
```

`status` 展示槽位 1–3。`start` / `stop` 可指定 2–9。

### 8.3 托盘

生产 MCP 隐藏启动，PID 写在生产 `.run/playwright-mcp.pid`。托盘随生产启动入口驻留，默认打开的控制台页面使用端口 `7580`。专用 Chrome 仍是普通窗口。

### 8.4 忽略规则

`.gitignore` 覆盖 `chrome-profile/`、`chrome-profile-*`、`workspace/`、`workspace-*`、`.run/`、`.run-*`、`.env` 与日志。`01_提交GitHub.bat` 会拒绝这些路径和密钥特征。Release 包不含登录态、任务报告和 `.env`。

---

## 9. 测试与进度

### 9.1 自动化测试

容器内文档测试使用标准库 `unittest`，通过临时目录替换 `server.WORKSPACE`，不读写真实工作区：

```text
docker run --rm --network none --entrypoint /opt/doc-mcp-venv/bin/python -v "<REPO_ROOT>/docker/tools/tests:/tests:ro" browsekit-tools:dev -m unittest discover -s /tests -v
```

宿主机 MCP CLI 冒烟：

```text
cd mcp-host
npm test
```

### 9.2 里程碑

- [x] Phase 0 & 1：目录与模板、专用 Chrome、Playwright MCP、下载目录锁到 `inbox/`。
- [x] Phase 2：Open WebUI 与 `browsekit-tools` 编排，三条工具链路可用。
- [x] Phase 3：政采与招标站点闭环；LibreOffice 无头转换；分项目归档。
- [ ] Phase 4：按 `015-FamilyOS` 的现有入口机制正式接入统一控制台。托盘已能打开 `7580` 端口上的控制台页面，接入本身尚未完成。
