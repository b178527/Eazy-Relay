# Eazy Relay

一个仅在本机运行的 HTTP 中继：把指定客户端发往 easynet 的请求单独交给本地代理或独立节点，其他软件不受影响。

当前版本：**v1.0.0**

## 功能

- **三种上游模式**：直连模式、代理模式、独立节点，用于不同网络环境。
- **订阅导入**：粘贴订阅链接即可导入节点；也支持选择本地 YAML 文件。
- **丢包率 / 稳定优选**：对每个节点连续探测 4 次，按丢包率从低到高排序，自动选中丢包率最低、延迟最低的节点。
- **独立 mihomo 内核**：`mihomo.exe` 随程序放在同一目录，不依赖 Clash Verge 或其他客户端；独立内核不占用 Clash 的端口。
- **轻量原生客户端**：C# / .NET Framework 4.x + WinForms，单 exe 约 260 KB；常驻托盘，无 Electron、无 Node、无 Python 运行时。
- **本地安全**：relay 仅监听 `127.0.0.1`；订阅链接只保存在本机配置中，不上传任何服务器。
- **实用细节**：客户端地址一键复制、开机自启、托盘菜单切换模式、节点延迟/丢包率一目了然。

## 三种上游模式

右键托盘 → 设置…，或通过右键菜单切换，顺序为 **直连模式 → 代理模式 → 独立节点**：

| 模式 | 说明 |
|---|---|
| 直连模式 | relay 直接连接目标站点，不经过代理 |
| 代理模式 | relay 通过本地 HTTP 代理转发请求（默认 `127.0.0.1:7897`） |
| 独立节点 | relay 使用订阅中的指定节点，独立 mihomo 内核 |

## 独立节点

- **订阅导入**：在“独立节点”设置里粘贴 Clash 兼容订阅链接，点「导入」；也可以点「文件…」导入本地 YAML。
- **内核随程序分发**：把官方 Windows amd64 版本的 `mihomo.exe` 放在 `Eazy Relay.exe` 同目录即可，程序优先使用它。
- **稳定优选**：节点列表带「丢包率」「延迟」两列；点「稳定优选」会连续探测每个节点（每节点 4 次，单次超时 3 秒），按丢包率从低到高排序，自动选中丢包率最低、延迟最低的节点；点「确定」后生效。
- 独立内核默认监听 `127.0.0.1:8791`，控制器 `127.0.0.1:9098`；两个端口都可以在界面里修改。
- 退出时自动结束独立内核；生成的 `node-core.yaml` 含节点凭据，停止时删除。
- 订阅缓存和内核临时配置在 `%LOCALAPPDATA%\EazyRelay\`；`config.json` 里会保存订阅链接。
- 切换模式或节点时 relay 保持监听；新节点启动期间到达的请求会自动等待节点就绪，不会出现 `127.0.0.1:8790` 连接被拒绝。正在进行中的请求仍会随旧节点停止而中断，客户端重试即可。

### 稳定优选规则

- 「丢包率」= 探测超时/失败次数 ÷ 4（`0%` / `25%` / `50%` / `75%` / `100%`）。
- 「延迟」= 成功探测的延迟（`xx ms` / `超时`，多次探测取平均）。
- 按 **丢包率升序 → 延迟升序** 排序，自动选中第一位（0% 丢包优先，平手取延迟更低的）；点「确定」保存并生效。
- 测速期间底部显示 `稳定性测速中… x/总数`，完成后显示最稳节点及其丢包率、延迟。
- 稳定性测速结束后（无论成功失败）自动结束临时内核，并清理含节点凭据的临时配置和缓存。
- 需要快速测试某个已选节点时，可用主设置里的「测试连接」。

### 订阅说明

- 默认使用 Clash 兼容 UA（`clash-verge/v2.2.0`）下载，订阅服务会返回 Clash YAML。
- 若返回通用 base64 节点链接，会提示“暂只支持 YAML 订阅”。
- 订阅里 `127.0.0.1` 的“剩余流量/套餐到期”占位项会自动过滤。
- 下载直连失败时，会尝试通过本机 `127.0.0.1:7897` 再下载一次。

## 设置

- 本地监听端口：默认 `8790`；客户端填 `http://127.0.0.1:<端口>/v1`
- 客户端地址：显示在监听端口右侧，点旁边「复制」按钮可复制当前显示的地址
- 目标站点 / 端口：默认 `www.easynet.cc:443`
- 独立节点：选择节点…（订阅链接、节点、稳定优选、内核、端口）
- 测试连接：代理模式测试 CONNECT；独立节点会临时启动内核测试；直连模式测试 TCP
- 开机自启：写入当前用户 Run 注册表项（`EazyRelay`）

> **目标站点只填域名。** `/v1` 属于请求路径，relay 会自动保留：`http://127.0.0.1:8790/v1/chat/completions` 会转发到 `https://www.easynet.cc/v1/chat/completions`。

## 客户端接入

1. 启动 `Eazy Relay.exe`（托盘）。
2. 右键托盘 → 设置 → 选择模式；使用独立节点时先点“选择节点…”导入订阅并选节点，保存。
3. 将任意 OpenAI 兼容客户端的 baseURL 设为 `http://127.0.0.1:8790/v1`，API Key 填上游服务提供的 Key（DSH 中可将对应 provider 的 `baseURL` 改为该地址）。
4. 若客户端同时配置了全局代理环境变量，请把 `127.0.0.1` 加入 `NO_PROXY`；也可删除客户端自己的代理环境变量，让 easynet 请求统一走 relay。

## 从源码构建

环境：Windows 10/11，系统自带 .NET Framework 4.x（`csc.exe`），无需额外 SDK 或 NuGet 包。

```bat
build.cmd
```

构建产物为根目录的 `Eazy Relay.exe`。节点模式还需要 `mihomo.exe`：

1. 到 [MetaCubeX/mihomo Releases](https://github.com/MetaCubeX/mihomo/releases) 下载 Windows amd64 版本（zip / gz 均可）。
2. 解压出 `mihomo.exe`，与 `Eazy Relay.exe` 放在同一目录。
3. 启动程序，在“独立节点”设置里确认内核路径。

构建过程只用到 `csc.exe` 和 `assets\` 下的图标资源；不需要 Python。

## 仓库结构

```text
Eazy-Relay/
  src/                      C# 源码
    Program.cs              托盘、配置应用、生命周期
    RelayServer.cs          本地 HTTP relay（SSE / chunked / 100-continue）
    NodeCore.cs             订阅下载解析、独立 mihomo 内核、稳定优选
    SettingsForm.cs         主设置窗口
    NodeSettingsForm.cs     独立节点窗口
    MenuForm.cs             托盘菜单
    Controls.cs             自绘控件
    Config.cs               config.json 读写与校验
    app.manifest            Per-Monitor V2 DPI、Common Controls v6
  assets/                   程序图标与 logo
  .github/workflows/        GitHub Actions 自动构建
  build.cmd                 编译脚本
  LICENSE                   GPL-3.0
  THIRD-PARTY-NOTICES.txt   第三方内核说明
  README.md
```

## 发布清单

发布 Release 时一起打包：

- `Eazy Relay.exe`
- `mihomo.exe`（独立内核，约 30 MB；GPL-3.0，详见 `THIRD-PARTY-NOTICES.txt`）
- `README.md`、`LICENSE`、`THIRD-PARTY-NOTICES.txt`

运行时不需要 Node / Python / PowerShell，只依赖 Windows 自带的 .NET Framework 4.x。

> 打包或上传前，请确认没有把 `config.json`、`relay.log`、`subscription.yaml`、`node-core.yaml` 等本机文件放进去：前两者可能包含节点信息，后两者可能包含订阅凭据。

## 配置示例

```json
{
  "mode": "node",
  "listenPort": 8790,
  "proxyHost": "127.0.0.1",
  "proxyPort": 7897,
  "targetHost": "www.easynet.cc",
  "targetPort": 443,
  "autoStart": false,
  "nodeName": "示例节点",
  "subscriptionUrl": "https://example.com/subscription",
  "profilePath": "%LOCALAPPDATA%\\EazyRelay\\subscription.yaml",
  "mihomoPath": "mihomo.exe",
  "nodeListenPort": 8791,
  "nodeControllerPort": 9098
}
```

## 常见问题

**目标站点是不是要填 `https://www.easynet.cc/v1`？**
不需要。界面里的「目标站点」只填域名 `www.easynet.cc`、端口填 `443`；`/v1` 是请求路径，客户端请求 `/v1/models` 时 relay 会转发到 `https://www.easynet.cc/v1/models`。就算填了带协议或路径的地址，程序也会自动去掉，只保留域名。

**报 `connect ECONNREFUSED 127.0.0.1:8790`？**
说明当时本机 relay 没有在监听。请先确认托盘里有 Eazy Relay 且设置里的监听端口是 8790；若正保存设置，等待约 1–2 秒再重试。

**流式回复中断或乱码？**
从 v1.0.0 起 relay 按完整的 SSE 行转发，不会再把 `data:` JSON 从中间切开；使用 v1.0.0 或更高版本即可。切换节点时旧的进行中请求会被中断，重试一次即可。

**之前的 mihomo 旧了怎么办？**
用官方 Windows amd64 版本替换程序目录里的 `mihomo.exe` 并重启程序即可；节点配置和订阅不受影响。

## 许可

Eazy Relay 以 **GNU General Public License v3.0** 发布，详见 [LICENSE](LICENSE)。

本项目使用/分发 [mihomo](https://github.com/MetaCubeX/mihomo)（GPL-3.0）作为独立代理内核，相关声明见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。
