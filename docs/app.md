# 桌面应用版（托盘常驻，单文件 exe）

同一个共享服务，换一种拿得出手的形态：**双击一个 exe，它就在托盘里常驻跑着**，没有黑窗口、没有浏览器标签页要自己管；看文件、传文件仍然用浏览器打开网页——访客和机主都是。

> 这一版 exe 里**不含任何浏览器内核**（没有 WebView2、没有 Chromium）。它只是把 Node 引擎和托盘外壳打成了一个文件：服务端是应用，用户端是网页。所以体积只有 ~34 MB（便携版约 89 MB），也不依赖 Edge。

## 下载与首次运行

到 [**Releases**](https://github.com/yourui233/best_lan-share/releases) 下载 `best-lan-share-app-<版本>-win-x64.exe`，双击即可。

- 首次运行：把内嵌的引擎解压到 `%LOCALAPPDATA%\lan-share\app\engine\<哈希>\`（校验 SHA-256 后才会启动），托盘出现图标，气泡显示本机地址，并**用默认浏览器打开引擎自带的安装向导**（选共享文件夹、端口、开机启动等）。配完点「打开共享」，页面自己跳到新端口，应用会在 2 秒内跟上。
- 之后每次启动：不弹浏览器，托盘常驻；双击托盘图标或点「打开网页」继续用。
- 首次运行到就绪通常 3–5 秒（大 exe 被杀软扫描时会慢一点）。

## 托盘菜单

| 菜单 | 作用 |
|-|-|
| 打开网页 | 用浏览器打开共享页面（与访客看到的是同一个页面） |
| 打开共享文件夹 | 在资源管理器里打开当前共享的目录 |
| 复制本机地址 | 把 `http://<本机局域网 IP>:<端口>/` 放进剪贴板 |
| 只读模式 | 勾选后重启服务，别人只能看和下载（配置写在 `lan-share.json` 的 `readOnly`） |
| 开机启动 | 勾选后写当前用户的启动项：`"<exe>" --tray`，登录后在托盘静默启动 |
| 状态… | 一个小窗：状态、地址、端口、共享目录、配置路径，带打开网页/复制地址/打开目录按钮 |
| 查看日志 | 打开日志目录（应用日志 + 引擎输出） |
| 重新启动服务 | 引擎异常或换过端口后手动拉起来 |
| 退出并停止共享 | 唯一会停掉服务的动作：引擎进程一起结束，端口释放 |

**关掉网页不影响服务**，服务在托盘里跑；只有「退出并停止共享」才真的停。

## 数据都在哪

| 路径 | 内容 | 说明 |
|-|-|-|
| `%APPDATA%\lan-share\lan-share.json` | 引擎配置（共享目录、端口、数据目录、只读…） | 与便携版**共用**，两边可以随时换着用 |
| `%APPDATA%\lan-share\app.json` | 应用状态（最近端口、上次启动的引擎 pid、自启/只读镜像） | 只给应用自己看 |
| `%LOCALAPPDATA%\lan-share\app\engine\<哈希>\` | 解压出来的引擎 | 首次运行解压一次，之后同哈希复用 |
| `%LOCALAPPDATA%\lan-share\app\logs\` | `app.log`、`engine.log` | 各 1 MB 截断，排查问题先看这里 |
| 共享目录 | 用户自己选的那个文件夹（文件 + 日期子目录） | 引擎按原逻辑写 `*_data` 目录放索引 |

## 命令行

| 命令 | 作用 |
|-|-|
| `best-lan-share-app.exe` | 正常启动（首次运行开向导，之后常驻托盘） |
| `best-lan-share-app.exe --tray` | 静默启动，不自动打开浏览器（开机启动用的就是这个） |
| `best-lan-share-app.exe --help` | 显示可用参数 |

## 和便携版的关系

两者共用同一份 `%APPDATA%\lan-share\lan-share.json`，共享目录、端口、只读模式都一致。可以都留着，但**不要把两个同时开在同一个端口**：应用版启动时发现端口已被占用，会让自己的引擎自动往后换一个口（不会去杀别人的进程）。如果之前有残留的孤儿引擎（应用被强杀过），下次启动会自动收编清理。

## 卸载

1. 托盘右键 →「退出并停止共享」。
2. 删掉 `best-lan-share-app-<版本>-win-x64.exe`。
3. 删掉 `%LOCALAPPDATA%\lan-share\app`（解压的引擎、日志、缓存）。
4. 想连配置一起清掉，再删 `%APPDATA%\lan-share`（**共享目录里的文件不会被碰**）。
5. 如果勾过「开机启动」，先在托盘里取消勾选，或删掉注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `BestLanShareApp`。

## 常见问题

- **杀软报毒/直接删掉 exe**：应用未签名，而且第一次运行会把内嵌的引擎 exe 释放到用户目录——这正是杀软最敏感的行为。加信任（把 exe 和 `%LOCALAPPDATA%\lan-share\app` 目录加白名单）即可。引擎本身是从官方 Node 二进制打进去的单文件，源码全在仓库里。
- **SmartScreen 拦一下**：点「更多信息 → 仍要运行」。没有代码签名证书，这是常态。
- **双击没反应/没窗口**：它在托盘里（Win11 默认折叠到 `^` 里）。看托盘图标，或看 `%LOCALAPPDATA%\lan-share\app\logs\app.log`。
- **首次运行向导没弹浏览器**：某些精简系统没有默认浏览器。托盘点「打开网页」或「复制本机地址」，用任意浏览器打开即可。
- **端口被占**：引擎会自己 +1 重试 10 次（向导模式下会提示可用端口），托盘提示里的地址是实际端口。
- **防火墙**：引擎监听 `0.0.0.0`，首次运行 Windows 可能询问，勾选**专用网络**。
- **别人连不上**：先在同一台机器上打开页面确认服务正常，再检查手机和电脑是否同一网段、路由器是否开了 AP 隔离。

## 从源码构建

```powershell
# 1) 先构建引擎（Node SEA 单文件，需要 Node >= 20，首次会联网取 postject）
npm run build:exe

# 2) 再构建应用（把引擎 gzip 进壳资源，用系统自带的 csc 编译，不需要 .NET SDK）
npm run build:app

# 产物：
#   dist\best-lan-share-<引擎版本>-win-x64.exe       便携版
#   dist\best-lan-share-app-<应用版本>-win-x64.exe   应用版（单文件，~34 MB）
```

构建细节：

- 引擎以 gzip（约 38%，实测 93 MB → 34 MB）作为托管资源嵌进 exe；首次运行时校验 SHA-256 后解压，之后按哈希复用。
- 应用版本号在 `app/App.cs` 的 `AppVersion` 常量里；引擎版本仍是 `package.json` 的版本。
- 引擎源码一行没改：构建脚本会打印引擎的 SHA-256 与 Release 说明对账（见 `dist\app-work\engine.sha256`）。
- 两文件兜底模式：把 `app/App.cs` 用 csc 直接编成 exe（不嵌 `engine.gz`），运行时同目录放 `best-lan-share-engine.exe`，或加 `--engine-exe <路径>` 指定外部引擎。
- 测试在仓库外的 `_lan_test/`（`test-app-selftest.js`、`test-app-wizard.js`、`test-app-lifecycle.js`、`test-app-autostart.js`、`test-app-single.js` + 原有引擎/页面/加密回归）。
