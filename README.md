# 018-BrowseKit

Windows 11 宿主机脚本加上 Docker 编排的 AI 浏览器与文档处理设施。专用 Chrome 保留真实登录态，`@playwright/mcp` 通过 CDP 接管页面；Open WebUI 与 `browsekit-tools` 提供工作区文件和文档转换。业务数据只落在对应环境的工作区沙箱内。

架构、镜像摘要、工具契约和安全边界见 [018_browsekit.md](018_browsekit.md)。

## 启动入口

| 场景 | 入口 | 作用 |
| :--- | :--- | :--- |
| 开发 | `scripts/Dev-BrowseKit.ps1` | `-Action up` 启动开发环境，`-Action down` 只停开发环境，`-Action prepare` 只准备目录。使用 `docker/docker-compose.dev.yml`，端口相对生产各加 10。 |
| 本机一键 | `scripts/Start-BrowseKitAll.ps1` | 按顺序拉起专用 Chrome、Playwright MCP，以及基础编排里的 Open WebUI 与工具容器。对应停止脚本是 `scripts/Stop-BrowseKitAll.ps1`。 |
| 生产桌面 | `<PROD_ROOT>\current\app\BrowseKit.App.exe` | 稳定入口。`current` 是指向当前版本目录的 NTFS 联接点，可固定到任务栏或做成桌面快捷方式，并可附加 `--auto-start`。应急停止是 `<PROD_ROOT>\current\scripts\Stop-BrowseKit.ps1`。 |
| 多槽位 | `scripts/slot.bat` | `start <N>`、`stop <N>`、`status`。N 为 2–9。槽位 1 由生产入口管理，此命令不改生产 Chrome。 |
| 发布 | `01_提交GitHub.bat` → `02_打包安装包.bat` → `dist\BrowseKit-Setup-vX.Y.Z.exe` | 先提交并推送，再读取上个版本号并允许手动输入，打包出可双击安装的 exe。安装后用桌面快捷方式启动。安装保留 `<PROD_ROOT>/data`，并把 `current` 联接点改到新版本目录。 |

发布脚本解析目录时，非空参数优先，其次是环境变量，最后才是内置默认位置。文档与示例只使用 `<RELEASE_ROOT>`、`<PROD_ROOT>` 这两个占位符。

## 端口

监听地址均为本机。槽位不启动第二套 WebUI，也不启动 MCPO。

| 环境 | WebUI | MCP | MCPO | Chrome CDP | 托盘控制台 |
| :--- | ---: | ---: | ---: | ---: | ---: |
| 生产 / 槽位 1 | 3000 | 8931 | 8932 | 8933 | 7580 |
| 开发（各 +10） | 3010 | 8941 | 8942 | 8943 | — |
| 槽位 N（2–9） | — | 8960+N | — | 8950+N | — |

7580 是托盘默认打开的控制台页面端口。BrowseKit 自身不在该端口监听。

槽位 2 示例：CDP `8952`，MCP `8962`。

## 环境变量

复制 `docker/.env.example` 为 `docker/.env` 后填写。`.env` 不入库。

| 变量 | 用途 |
| :--- | :--- |
| `OPENAI_API_BASE_URLS` | OpenAI 兼容接口地址。示例为 DeepSeek 兼容地址。 |
| `OPENAI_API_KEYS` | 上述接口的密钥。 |
| `ENABLE_OLLAMA_API` | 是否启用 Ollama。示例为 `false`。 |
| `WEBUI_SECRET_KEY` | Open WebUI 会话密钥。使用 32 位十六进制随机串。 |
| `MCPO_API_KEY` | 工具服务 Bearer 密钥。使用 32 位十六进制随机串。 |
| `ENABLE_SIGNUP` | 自助注册开关。示例为 `true`，便于本地创建第一个管理员；建号后建议改回 `false`。 |

进程级变量：

| 变量 | 用途 |
| :--- | :--- |
| `BROWSEKIT_RELEASE_ROOT` | Release 根目录。显式参数为空时采用；再空则使用内置默认，文档中记为 `<RELEASE_ROOT>`。 |
| `BROWSEKIT_PROD_ROOT` | 生产根目录。优先级与上一行相同，文档中记为 `<PROD_ROOT>`。 |
| `BROWSEKIT_CHROME_EXE` | 专用 Chrome 可执行文件。该路径存在时优先使用，否则查找标准安装位置下的 `Google\Chrome\Application\chrome.exe`。 |
| `BROWSEKIT_MCP_OUTPUT_MAX_SIZE` | Playwright MCP `--output-max-size`。须为正整数。未设置或非法时，再读 `PLAYWRIGHT_MCP_OUTPUT_MAX_SIZE`；仍不可用则为 `52428800`（50 MiB）。 |
| `BROWSEKIT_MCP_CLI` | 可选。指向已存在的 `@playwright/mcp` CLI 时优先使用。 |

## 自动化测试

文档转换测试在已构建的 `browsekit-tools:dev` 中离线运行，只读挂载测试目录：

```text
docker run --rm --network none --entrypoint /opt/doc-mcp-venv/bin/python -v "<REPO_ROOT>/docker/tools/tests:/tests:ro" browsekit-tools:dev -m unittest discover -s /tests -v
```

浏览器 MCP 冒烟在 `mcp-host/` 执行，使用仓库里已有的 `node_modules`，不会安装新依赖：

```text
npm test
```

`npm test` 先确认 `node_modules/@playwright/mcp/cli.js` 存在，再执行 `node ./node_modules/@playwright/mcp/cli.js --help`，两步都成功时退出码为 0。
