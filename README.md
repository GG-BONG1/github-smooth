# GitHub 畅行助手（GitHubSmooth）

仓库：<https://github.com/GG-BONG1/github-smooth> · License: MIT · Windows 10/11 · .NET Framework 4.x

一个 Windows 单文件 exe：**在直连 GitHub 基本不可用的网络里，用本机只读网关 + 公共镜像把 GitHub 公开内容打开、把 Release / ZIP / Raw 下载下来。**

> 不是 VPN，不翻墙，不代理 GitHub 以外的站点；只读、公开内容、全部走现成的公共镜像/代理。

## 仓库内容与获取 exe

| 路径 | 说明 |
|---|---|
| `src/` | 完整 C# 源码（无第三方依赖，Windows 自带 `csc.exe` 直接编译） |
| `build.ps1` | 一键构建脚本（产物 `dist/GitHubSmooth.exe`） |
| `assets/` | 应用图标 |
| `shots/` | 实机截图（主界面、下载面板、官方登录页、网关里的仓库页、搜索页） |
| `.github/workflows/build.yml` | GitHub Actions：每次 push 构建 exe 并上传 artifact；推送 `v*` tag 时自动创建 Release，附带 `GitHubSmooth.exe` |
| `tools/` | 图标生成与窗口截图辅助脚本（开发用） |
| `data/`、`dist/`、`*.exe` | **不入库**（`.gitignore` 已忽略）；`data/` 首次运行时生成 |

**获取 exe**：

- **直接下载**：[Releases v1.0.0](https://github.com/GG-BONG1/github-smooth/releases/tag/v1.0.0) → `GitHubSmooth.exe`（199 KB，CI 自动构建）；
- 本地 Windows 10/11 运行 `powershell -ExecutionPolicy Bypass -File .\build.ps1` → `dist\GitHubSmooth.exe`（可改名为 `GitHub畅行助手.exe`）；
- 或从 GitHub Actions 的 artifacts 下载；
- 或推送 `v*` tag，自动构建并发布新的 Release。

> exe 在普通桌面账户下会把数据放在 `%LOCALAPPDATA%\GitHubSmooth`，下载目录优先 `下载\GitHubSmooth`；当这些路径不可写时（受限/沙箱会话）回退到 exe 同级的 `data\`。开发机就是后一种情况。界面上“打开数据目录”可定位实际路径。

## 实机效果（2026-12-19，本机网络）

| 目标 | 直连 | 走本工具 |
|---|---|---|
| `github.com` 首页（534 KB） | 超时 | **2.5 秒**，样式/脚本/头像全部正常 |
| `microsoft/vscode` 仓库页 | 超时 | **1.4–3 秒**，文件列表正常渲染 |
| Issue / Releases 页面 | 超时 | **1.9 秒 / 3.3 秒**，正常打开 |
| 仓库搜索 `vscode` | 超时 | **1.1 秒**，20 条结果 |
| Release 资产 `gh_2.63.2_windows_amd64.zip`（12.5 MB） | 超时 | **30.8 秒**（6 线程 × 多镜像，约 400 KB/s），ZIP 可正常解压，SHA256 与官方 `checksums.txt` 一致 |
| Raw 文件 `Node.gitignore` | 超时 | **0.2 秒** |
| `git clone` 通道 | 超时 | 已验证各主要镜像的 smart-http `info/refs` 返回 200；开发环境未把 git 放进 PATH，未跑完整 `git clone` |
| GitHub 账号登录 | 直连时好时坏 | 真实账号走通：密码 → 设备验证（邮箱验证码）→ 登录成功（14:25，见下） |

截图：

![主界面](shots/gui-main.png)

![加速下载面板](shots/gui-download.png)

![网关里的 GitHub 仓库页（本地 127.0.0.1:18613）](shots/gateway-repo.png)

![仓库搜索（GitHub API 兜底）](shots/gateway-search.png)

## 快速开始

1. 双击 **`GitHub畅行助手.exe`**。首次启动会：
   - 在 `127.0.0.1:18613` 启动本地只读网关；
   - 自动做一次线路体检（约 15–45 秒，加载镜像列表、测延迟/下载速度）；
   - 自动用 **Microsoft Edge** 打开 **`http://127.0.0.1:18613/`**（如果没弹出，点主界面“打开 GitHub”）。
   - 本机系统默认浏览器是夸克，本工具默认**不改系统默认**，只让自己打开的所有链接（打开 GitHub、登录、地址栏、自动启动、第二实例）优先走 Edge；找不到 Edge 时才回退系统默认。主界面勾选“**优先用 Edge 打开**”可随时切回默认浏览器（默认已勾选）。
2. 在浏览器里像平常一样点仓库、看 Issue、翻 Releases。页面链接、图片、脚本都会自动改写到本地入口，**留在本地网关里**。
3. 想打开别的仓库：把链接粘到主窗口输入框，回车或点“加速打开”。输入 `owner/repo` 也行；输入普通关键字会走仓库搜索。
4. 下载文件：点“加速下载文件…”，粘贴 Release / Raw / ZIP 链接，自动多线程 + 多线路下载；也可以点“复制加速链接”丢给 IDM / aria2。
5. Clone：粘贴仓库链接后点“复制 Git Clone 命令”，复制出的命令自带当前最快的 clone 线路。
6. 关闭主窗口会最小化到托盘，网关继续工作；**退出请右键托盘图标 →“退出”**（或在托盘点“退出”）。
7. **要登录 / 做账号操作**：点主界面绿色按钮 **“登录 GitHub（官方）”**（或只读页面左下角“登录（官方）”、托盘菜单“登录 GitHub（官方通道）”）。它打开的是 `http://localhost:18613/login`：**官方通道只把请求转发给官方 github.com，不经过任何公共镜像**。当前网络对 GitHub 直连时好时坏，若显示“官方通道暂时连不上”，等一会儿刷新重试即可（详见下一节）。

> 两个入口是两套身份：`http://127.0.0.1:18613` 是只读加速（公开内容、快、不登录）；`http://localhost:18613` 是官方登录通道（直连、可登录/写入、较慢）。浏览器按 host 隔离 Cookie，互不共享，这是有意的安全设计。

### 建议点的位置

- “线路体检”里的“**重新测速**”：公共镜像时好时坏，下载失败 / 变慢时先点它。
- “**日志**”：看每次请求、体检、下载跳转去了哪条线路。
- “**使用说明**”：完整使用与安全说明；也可以打开网关里的 `http://127.0.0.1:18613/__about`。

## 登录 GitHub（官方通道）

**为什么不能直接在只读入口登录**：只读入口的页面与资源来自 GitHubFast 和公共代理；如果在那里登录，账号、密码、Cookie、Token 会经过第三方，这是不可接受的。所以登录走独立的 `localhost` 来源：

```
浏览器 ──http://localhost:18613（官方通道）──► 本地网关 ──直连──► github.com / api.github.com
                                               ├─ HTML / 302 / POST / Cookie / CSRF 原样转发（只给官方）
                                               ├─ Set-Cookie 去掉 Domain 后回给浏览器（存到 localhost 来源）
                                               ├─ /__asset / __uc / __avatar 静态资源：CDN/镜像（不带 Cookie）
                                               ├─ /__raw 官方直连读取（私有仓库 Raw 也能认证）
                                               └─ 不走任何公共镜像的 HTML / POST / API 请求
```

- **入口**：主界面绿色按钮“登录 GitHub（官方）”→ `http://localhost:18613/login`；只读页面左下角“登录（官方）”、托盘菜单同款入口。
- **登录方式**：官方登录页（密码 + TOTP 验证码；**Passkey/WebAuthn 大概率不可用**，因为浏览器看到的来源是 localhost 而不是 github.com）。登录后在同一 `localhost` 来源里完成 Star/Fork、Issue/PR 评论、通知、设置、私有仓库浏览等。
- **身份隔离**：只读入口是 `127.0.0.1`，登录通道是 `localhost`；浏览器 Cookie 按 host 隔离，两边登录态互不共享。跳回只读入口后 Star 按钮等只读操作不生效是正常的。
- **直连可靠性**：这条网络对 GitHub 直连很挑，所以官方通道做了：
  - 用 DoH（223.5.5.5 / 223.6.6.6）+ 内置官方 IP 池解析干净 IP；
  - 用 `curl.exe` 通过 `--resolve host:443:IP` 带 SNI 连接指定 IP（绕开被污染的本地 DNS）；
  - GET/HEAD **并发竞速**最多 6 个候选 IP（每个 connect 5 s / max-time 16 s），取最先完整返回的那个，并记住好 IP；
  - POST/写请求先用一次无害 GET（`/robots.txt`）竞速探出当前可用的 IP，再把写请求只发给这个 IP；仅在“连接从未建立”（curl 6/7/35 或连接超时且无 HTTP 状态）时才换 IP 重试，避免重复提交；
  - 页面 3xx **交给浏览器跟随**（见下），只有 Raw/API 才由网关内部跟随重定向并合并 `Set-Cookie`；
  - 临时文件（带 Cookie 的请求配置、POST body、响应头/体）放在 `data\tmp\` 并在请求结束后删除；Cookie/body 通过 curl 的标准输入传递，不进入命令行参数。
- **重定向交给浏览器（修复“提交后 404 / 停在 /session”）**：早期版本由网关在内部跟随 POST 之后的重定向，可能用旧 Cookie 去请求新地址，导致登录/2FA 流程落到 404。现在官方通道**不再内部跟随页面重定向**：GitHub 返回的 3xx 连同新的 `Set-Cookie` 直接回给浏览器（`Location` 里的 github.com 改写为 `localhost`），由浏览器按标准流程更新 URL、携带新 Cookie 继续（登录成功后的 302 → `/`、设备验证/2FA 跳转等）。`/settings/profile`（未登录）实测返回 `302 Location: http://localhost:18613/login?return_to=...`，由浏览器跟随。
  - 如果还看到 `localhost:18613/session` 的 404：那通常是旧的 POST 结果页被刷新/回到旧标签；**重新点主窗口“登录 GitHub（官方）”开一个新登录页**再试（POST 页面刷新会变成 GET /session，GitHub 会 301 到 /login）。登录失败时应停留在 `/session` 并显示“Incorrect username or password.”等官方错误提示。
- **实测（2026-12-19 14:02–14:26）**：
  - 官方登录页 **200 / 46 KB / 0.5–2.1 秒**；`Set-Cookie` 正常回传、CSRF token 正常、表单 action 改写为 `/session`；Edge 无头浏览器完整渲染官方登录页（见下图）。
  - **登录 POST 链路**：不存在的用户名 → GitHub 反枚举的 SSO 假页面（`Single sign-on to <随机名>`，GitHub 的行为）；存在账号（演示账号 `octocat`）+ 错误密码 → GitHub 标准 “Incorrect username or password.”（200 / 1.4 秒）；Edge 无头端到端填表提交同样停在 `/session` 显示该错误（不再 404）。
  - **真实账号登录成功（14:24–14:25）**：`POST /session → 302 /sessions/verified-device`（GitHub 设备验证：向账号邮箱发送 6 位验证码）→ 提交验证码 `POST /sessions/verified-device → 302 /`（`Set-Cookie 10`）→ 已登录状态访问成功。全程凭据只经过官方 `github.com`，没有经过任何公共镜像；本工具不记录密码/验证码，日志只有“方法 + 路径 + 状态码 + Set-Cookie 数量”。
  - 直连稳定性：14:04–14:07 等时段本机到 GitHub 直连整体超时（裸 `curl` 用多个官方 IP 访问 `/login` 也超时），此时官方通道返回 502 提示页（“官方通道暂时连不上”），**只读加速入口不受影响**（首页/搜索/下载仍正常）；直连恢复后无需改设置，刷新即可。
  - Edge 实测：`http://localhost` 会接受并回传 `Secure` 与 `__Host-` Cookie（本地测试页验证），所以登录态能保存在 localhost 来源。
- **限制**：官方通道完全受直连质量影响；`git push`、私有仓库的 codeload 归档/ZIP 大文件下载仍可能不可用（Release 资产走签名 URL、Raw 走网关代理，通常可用）；官方 API 偶尔也会超时；只读入口和官方通道的登录态不互通。

![官方登录通道里的 GitHub 登录页（localhost:18613）](shots/gateway-login.png)

## 它做了什么

```
浏览器 ──http://127.0.0.1:18613──► 本地网关（只读加速）
                                     ├─ 页面 HTML ← GitHubFast 网页镜像（命令行 UA，gzip，改写链接）
                                     ├─ /assets/* ← github.githubassets.com（经 gh-proxy 系镜像，本地磁盘缓存）
                                     ├─ 头像/图片 ← avatars/user-images/camo 原始域名 → 镜像 → usercontent 兜底
                                     ├─ /__raw/* ← 当前最快的公共文件镜像
                                     ├─ /__api/* ← GitHub API（gh-proxy 系镜像；搜索兜底）
                                     ├─ Release/ZIP 下载 → 302 到最快文件镜像
                                     └─ /login 等写操作 → 拦截并指向官方通道
浏览器 ──http://localhost:18613──► 本地网关（官方登录通道）
                                     └─ 直连 github.com / api.github.com（干净 IP 池 + curl 竞速/重试）
主窗口 ── 线路体检（11 条文件镜像 + 网页镜像 + 直连）
       ── 多线程/多线路下载器（Range 分片、失败换线路、可取消）
       ── 官方登录通道 / Git Clone 命令 / 加速链接 / 日志 / 托盘
```

- **网页镜像**：`githubfast.com` 是公开的 GitHub 网页镜像，但它明确只允许 git/CLI 客户端访问（浏览器 UA 会得到 “only git and CLI access are allowed” 页面），所以由本地网关以普通 HTTP 客户端身份抓取，再把 HTML 里的域名改写到 `127.0.0.1`，并补齐它缺失的图片/样式资源（它在 `assets.githubfast.com` 上的资源被 Cloudflare 1014 拦了，网关改从 `github.githubassets.com` 取）。**本机直连 `github.githubassets.com` 可用，但 `githubfast` 的网页只对 CLI 开放，因此不能简单把浏览器指过去。**
- **搜索**：网页镜像的 `/search` 被 GitHub 二级限流（`Retry-After: 3600`），所以搜索改由网关调用 GitHub API（未登录约 10 次/分钟），在本地渲染结果页；只支持公开仓库和用户搜索，代码/Issue 搜索需要登录，会降级成仓库搜索并提示。
- **下载**：Release 资产 / 归档 / Raw 由 `Downloader` 直接向公共文件镜像请求（Range 分片，6 线程轮换镜像），任一线路失败自动换下一条；网关里的下载链接则 302 到当前最快的镜像，让浏览器自己下载。

### 文件线路池（启动时并行体检）

| 线路 | 说明 |
|---|---|
| gh-proxy CDN (`cdn.gh-proxy.org`) | 快，Raw / 下载 / Clone / API 都支持 |
| gh-proxy.com | 老牌线路，API 支持 |
| gh-proxy.org | 中等速度，Clone 支持 |
| imciel (`ghproxy.imciel.com`) | 下载快，但偶发 403/超时 |
| chenc.dev、skybyte.me、cnxiaobai、ghproxy.icu、ghproxy.net、gitproxy.127731 | 备用 Raw / 下载线路 |
| GitHubFast (`githubfast.com`) | 既是网页来源，也支持 Raw / Release / Clone（较慢，兜底） |

体检结果写入 `data\settings.ini`（`BestDownload` / `BestRaw` / `BestClone` / `BestApi`），下次启动先沿用，再后台重新测。**公共镜像可能随时失效或被限流**；点“重新测速”即可换线，也可以编辑 `src/Mirrors.cs` 里的列表后重新编译。

## 安全边界（请读）

1. **只在官方通道登录**：只读入口（127.0.0.1）的登录、注册、设置、通知、Star/Fork、评论、Push 等写操作全部被拦截；**不要在只读入口输入 GitHub 账号、密码、Token**。登录请用主界面“登录 GitHub（官方）”→ `http://localhost:18613/login`，这个来源下的 HTML、POST、Cookie、CSRF Token 只转发给官方 github.com / api.github.com，不经过公共镜像。只读入口与官方通道的 Cookie/登录态互不共享。
2. **第三方信任（只读入口）**：只读入口的页面与文件经过公共镜像/代理，它们**能看到、理论上也能篡改**传输内容。下载可执行文件请核对官方 SHA256/签名；本工具对下载的 Release 只做完整性（ZIP 可解压）验证，不做签名校验。本机实测中下载的 `gh_2.63.2_windows_amd64.zip` 与官方 checksums 一致（见下）。
3. **不是 VPN**：不改变系统路由/代理，不绕过网络管制，不能访问私有仓库的 git push、不能访问 GitHub 以外的站点（粘贴外站链接只是用默认浏览器直连打开）。合规问题请自行按当地法规判断。
4. **本地页面会执行镜像送来的 GitHub JS**（只读入口，否则页面无法正常渲染）。网关只监听 `127.0.0.1`，拦截写操作，不代理任意站点；但镜像若被投毒，其 JS 理论上能在只读入口页做只读请求或对外发请求。介意的话请只用它看公开内容，不要登录。官方通道的 JS 来自官方 github.com。
5. **直连质量**：官方通道完全依赖直连，当前网络时好时坏（有时登录页 2 秒内打开，有时所有候选 IP 都超时）；超时请刷新/稍后重试，或使用可信的合规线路。只读入口的镜像限流：网页 429 等 1–5 分钟；搜索 403/429 等 1 分钟；过度刷新会被 GitHubFast 临时封禁出口。
6. **无数字签名**：exe 是本地编译的，可能出现 SmartScreen“未知发布者”提示；选择“更多信息 → 仍要运行”，或自行用 `build.ps1` 重新编译。
7. **官方通道的登录尝试**：登录页与登录 POST 由本机网关转发；本工具不保存你的密码/Token（POST body 只在内存和 `data\tmp\` 临时文件中，请求结束即删；Cookie 只在你的浏览器 localhost 来源里）。仍请只在信任本机环境时使用。

## 命令行

```powershell
dist\GitHubSmooth.exe                          # 图形界面（默认，自动打开浏览器）
dist\GitHubSmooth.exe --no-open                # 只开界面，不自动开浏览器
dist\GitHubSmooth.exe --server [--port 18613]  # 只运行本地网关（无窗口，适合计划任务/守护）
dist\GitHubSmooth.exe --probe                  # 只做线路体检并写入设置
dist\GitHubSmooth.exe --download <url> [--out <path>]
                                               # 命令行多线程下载（设置里没有最优线路时会先体检）
dist\GitHubSmooth.exe --help
```

- 单实例：已有一个实例时再次双击，会直接打开现有网关地址然后退出。
- 端口被占用时自动尝试 18614–18638；实际端口写回设置并在主界面显示。
- 设置 / 日志 / 缓存 / 下载位置默认见主界面“打开数据目录”；受限会话里为 exe 同级 `data\`。

## 目录结构

```
github-smooth/
├─ README.md
├─ LICENSE                    # MIT
├─ .gitignore / .gitattributes
├─ build.ps1                  # 编译：csc.exe (Framework64 v4.0.30319)
├─ app.manifest               # 系统级 DPI 感知 + asInvoker
├─ assets/app.ico, icon-256.png
├─ shots/                     # 实拍截图（README 使用）
├─ tools/make_icon.py         # Pillow 生成图标（可选）
├─ tools/capture.ps1          # DPI 感知窗口截图（开发验证用）
├─ .github/workflows/build.yml# CI：构建 / artifact / tag 自动发 Release
├─ src/
│  ├─ Program.cs              # 入口、CLI 模式、单实例
│  ├─ MainForm.cs             # 主界面、托盘、交互
│  ├─ DownloadForm.cs         # 下载面板 + 自绘进度条
│  ├─ Downloader.cs           # 多线程/多线路下载引擎、URL 规范化、文件名推断
│  ├─ Gateway.cs              # 本地网关：只读加速 + 官方登录通道（Cookie/POST/CSRF/重定向）
│  ├─ DirectCurl.cs           # 官方通道直连客户端：DoH 干净 IP + curl --resolve 竞速 + 好 IP 记忆
│  ├─ MiniHttp.cs             # 基于 TcpListener 的极简 HTTP/1.1 服务（含请求体、多 Set-Cookie）
│  ├─ Mirrors.cs              # 镜像池、体检、择优、GitHubFast 原生 URL 映射
│  ├─ Common.cs               # 路径/设置/日志/浏览器选择
│  ├─ Theme.cs                # 深色主题、高 DPI 手动缩放、Win32 辅助
│  └─ AssemblyInfo.cs
└─ data/                      # 运行数据（.gitignore 忽略；可删，自动重建）
   ├─ settings.ini
   ├─ logs/app.log
   ├─ cache/                   # 资源与图片缓存
   └─ downloads/               # 默认下载目录（普通账户下是 下载\GitHubSmooth）
```

## 发布到 GitHub（Releases / Actions）

仓库默认分支 `main`。推送后 GitHub Actions 会自动构建 `dist/GitHubSmooth.exe` 作为 artifact；推 `v*` tag 时会创建 Release 并附上 exe：

```powershell
git init -b main
git add .
git commit -m "feat: GitHub 畅行助手 v1.0.0"
git remote add origin https://github.com/GG-BONG1/github-smooth.git
git push -u origin main

# 发版（CI 自动构建 exe 并挂到 Release）
git tag v1.0.0
git push origin v1.0.0
```

- 工作流见 `.github/workflows/build.yml`；不需要在仓库里提交 exe（`.gitignore` 忽略 `dist/`、`*.exe`、`data/`）。
- 首次 push 时 Git Credential Manager 会弹出 GitHub 登录/授权；如果直连 GitHub 不稳定，多试几次或用你自己的网络完成 push。

## 构建

环境：Windows 10/11 + .NET Framework 4.x（系统自带 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）。无需 SDK、无需 NuGet。

```powershell
cd github-smooth
powershell -ExecutionPolicy Bypass -File .\build.ps1
# 产物：dist\GitHubSmooth.exe；复制/改名为 GitHub畅行助手.exe 即可
```

> 注意：`build.ps1` 不会自动结束正在运行的旧实例；重新编译前请先退出托盘里的程序。

## 验证记录（本机）

- 网关：首页 200 / 534 KB / 2.5 s；仓库页 200 / 355 KB / 1.4 s；Issue、Releases、搜索页均 200；HTML 内无 `githubfast.com` / `github.com` 残留（全部改写为 `127.0.0.1:18613`）。
- 静态资源：CSS 首次 0.36 s，二次命中磁盘缓存 0.003 s；头像/图片代理成功。
- Raw：`Node.gitignore` 0.18–0.2 s。
- 搜索：`/search?q=...` 0.5–1.4 s，20 条结果，头像正常。
- 下载：12.5 MB Release 6 线程多镜像 30.8 s；ZIP 可解压；SHA256 `da7eaeb29cd9251cc477402681efc72ac2283ced94e63a69c1e3bc9aca99eb9b` 与官方 `gh_2.63.2_checksums.txt` 一致。
- 下载跳转：`/cli/cli/releases/latest/download/...` 通过 API 解析到 `v2.108.0` 后 302 到镜像。
- GUI：主界面、下载面板（含一次真实 Raw 下载并“✓ 下载完成”）、登录拦截页、搜索页均实拍（见 `shots/`）；高 DPI（200%）下布局正常。主界面已加绿色“登录 GitHub（官方）”按钮与“优先用 Edge 打开”勾选（默认勾选，`PreferEdge=1`）；应用日志出现“用 Edge 打开: ...”，已在 Edge（非夸克）中打开只读入口与官方登录页（登录页实拍 `shots/gateway-login.png` 与桌面实测）。未修改系统默认浏览器。
- 官方登录通道：`http://localhost:18613/login` 多次加载成功（200 / 46 KB / 0.5–2.1 s；`Set-Cookie` 回传、CSRF token、表单 action 改写 `/session`）；Edge 无头浏览器渲染登录页成功（`shots/gateway-login.png`）。POST `/session` 全链路：不存在的用户名 → GitHub 反枚举 SSO 假页面；存在账号（octocat）+ 错误密码 → GitHub 标准 “Incorrect username or password.” 错误页（200 / 1.4 s）→ Cookie、CSRF、POST、Origin/Referer 均验证通过。**浏览器端到端**（Edge headless + CDP）：自动填写 octocat/错误密码并提交表单 → `GET /login 200` → `POST /session 200` → 页面停在 `/session` 并显示 “Incorrect username or password.”（不再 404）；`GET /settings/profile`（未登录）→ `302 Location: http://localhost:18613/login?return_to=...`（重定向交给浏览器）。**真实账号登录**：`POST /session → 302 /sessions/verified-device`（设备验证，邮箱验证码）→ `POST /sessions/verified-device → 302 /`（`Set-Cookie 10`）→ 已登录成功（2026-12-19 14:25，开发机实测；凭据只经过官方 github.com）。直连中断时（14:04–14:07 等）官方通道返回 502 提示页，只读入口不受影响；直连恢复后刷新即可。Edge 本地测试确认 `http://localhost` 会保存并回传 `Secure` 与 `__Host-` Cookie。
- 环境差异说明：本次会话里 `%LOCALAPPDATA%` 等路径不可写、`HttpListener` 不受支持，所以程序用了 exe 同级 `data\` + 自带 `TcpListener` HTTP 服务；在普通桌面账户下会优先用 `%LOCALAPPDATA%`，两套实现同一份源码。

## 故障排查

| 现象 | 处理 |
|---|---|
| 点开链接还是跳到夸克 | 确认主界面勾选了“优先用 Edge 打开”（默认勾选）；或机器上没装 Edge（会自动回退默认浏览器）。本工具不会改系统默认浏览器 |
| Edge 提示“现有实例正在以提升的权限运行，是否要用普通权限重启现有实例？” | 这是 Edge 自身对“已有管理员权限实例”的提示（之前用管理员身份开过 Edge）。点“否”保留现有 Edge、或点“是”让 Edge 以普通权限重启都行；不影响登录页地址 |
| 点“登录 GitHub（官方）”后显示“官方通道暂时连不上” | 本机到 GitHub 直连超时（当前网络时好时坏）；等一会儿刷新重试；只读加速入口不受影响。官方通道会并发试多个干净 IP 并自动重试一次 |
| 登录后回只读入口发现没登录 | 正常：`localhost` 与 `127.0.0.1` 是两套身份，Cookie 不共享；账号操作请留在官方通道页面 |
| 登录页能打开但提交后报错 | 把页面提示/日志发我；官方通道用密码 + TOTP，Passkey 可能不可用；若直连中断也会失败 |
| 点登录后停在 `localhost:18613/session` 并 404 | 重新点“登录 GitHub（官方）”开新登录页再试（旧版重定向处理的 bug 已修：现在 3xx 交给浏览器跟随，不再内部用旧 Cookie 追跳转）；不要刷新 POST 结果页；仍出现请把日志（主界面“日志”）发我 |
| 打开 GitHub 页面报“网页镜像暂时不可用” | GitHubFast 被限流/维护；等几分钟点重试，或稍后再开 |
| 页面 “镜像站限流了”（429） | 等 1–5 分钟再刷新；不要连续快速刷新 |
| 搜索失败 / 403 | GitHub API 未登录限流（约 10 次/分钟），等 1 分钟再搜 |
| 下载失败或很慢 | 主界面点“重新测速”；下载面板点“开始下载/再次下载”重试；失败会自动换线 |
| 端口被占用 | 程序自动换端口；状态栏会显示实际地址 |
| 找不到数据/日志 | 主界面“打开数据目录”或“日志”对话框里的“打开日志文件” |
| 托盘里没有图标 | 可能被隐藏；重新双击 exe（第二实例会打开现有网关）或查看任务管理器是否有进程 |
| 杀软/SmartScreen 拦截 | 本地自编译无签名；允许运行或自行 `build.ps1` 构建 |
| git 命令提示找不到 git | 本工具不捆绑 Git；用复制的 `git clone` 命令前需本机有 git（Git for Windows 或任意 PortableGit） |

## 已知限制

- 只读入口只处理公开内容：不登录、不写入；登录/写操作只在 `localhost` 官方通道做，且受直连质量影响（可能 502，需要重试）。
- 官方通道已验证真实账号的“密码 + 邮箱设备验证”登录（14:25 登录成功）；Passkey/WebAuthn 可能因来源不是 github.com 而失败；TOTP/短信等其他 2FA 形式、SSO 若跳转到外部域名可能离开本机通道，需要自行判断。
- 官方通道：`git push`、私有仓库 codeload 归档/ZIP 大文件下载、大附件上传可能受限；Release 资产通常走签名 URL 重定向、Raw 走网关直连代理。
- 只读入口页面来源依赖 GitHubFast（当前唯一可用的 CLI 型网页镜像）；它限流时页面会暂时打不开。搜索与文件下载有独立备用线路。
- 依赖公共镜像/代理，可用性与速度随时变化；公共镜像无法保证长期稳定。
- 只读入口页面里的部分动态功能（实时提交信息、部分 Turbo 局部刷新）可能降级或缺失；核心浏览、代码、Issue、Releases、搜索、下载可用。
- 不支持 GitHub 之外的网站加速，也不支持私有仓库的 Git LFS 写入。
- 开发环境未把 git 加入 PATH，因此没有跑完整 `git clone` 实测；已验证各主要镜像的 smart-http `info/refs` 返回 200（与 git 客户端同协议端点）。仓库本身用 PortableGit 2.55 初始化并提交。
- 官方通道依赖系统自带 `curl.exe`（Win10 1803+ 自带）做指定 IP 连接与并发竞速；缺失时自动回退到 .NET 直连（更容易被污染 DNS 影响）。
- 浏览器优先 Edge（主界面“优先用 Edge 打开”，默认勾选，设置项 `PreferEdge`）；不会修改系统默认浏览器。Edge 未安装时自动回退系统默认浏览器。

## 参考

- GitHubFast：`https://githubfast.com`（公开 GitHub 网页镜像，仅 CLI/git 访问）
- 公共文件代理实测可用：`gh-proxy.com`、`cdn.gh-proxy.org`、`gh-proxy.org`、`ghproxy.imciel.com`、`github.cnxiaobai.com`、`ghproxy.mirror.skybyte.me`、`github.chenc.dev`、`ghproxy.icu`、`ghproxy.net`、`gitproxy.127731.xyz`
- 搜索兜底与下载跳转：GitHub REST API `/search/repositories`、`/search/users`、`/repos/{owner}/{repo}/releases/latest`
- 参考思路：GitHub520 / FastGithub / gh-proxy 生态的镜像列表（仅作路线参考，未拷贝其代码）
