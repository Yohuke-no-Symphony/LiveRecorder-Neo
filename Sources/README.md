# 开发与部署

项目介绍和安装步骤见[仓库首页](https://github.com/Yohuke-no-Symphony/LiveRecorder-Neo#快速部署)。本页同时随服务端发布包提供。

## 源码开发

需要 .NET 10 SDK、Node.js 22.12+、pnpm、MongoDB 8.x，以及支持 H.264/AAC 的 FFmpeg 和 ffprobe。以下命令从仓库根目录执行。

```sh
git submodule update --init --recursive
dotnet run --project Sources/Yohuke.LiveRecorder.Server -- --urls http://127.0.0.1:9089 --config /绝对路径/settings.json
```

另开终端启动前端：

```sh
cd Sources/WebUI
pnpm install --frozen-lockfile
pnpm dev
```

访问 `http://127.0.0.1:5784`，首次使用按安装向导完成配置。后端地址默认是 `http://127.0.0.1:9089`；需要修改时，在 `Sources/WebUI/.env.development.local` 设置 `VITE_API_BASE_URL` 并重启前端。

前后端使用相同主机名与协议。更换前端端口时，同步修改服务端 `appsettings.Development.json` 中的 `WebUI:DevelopmentOrigins`。开发环境的 OAuth 回调地址为 `http://127.0.0.1:5784/oauth/callback/提供方标识`。

### 本机 Debug Worker

启动本机 Debug Server 并完成安装后，在仓库根目录用 PowerShell 7.4 或更高版本启动 Worker。

```powershell
pwsh ./scripts/start-debug-workers.ps1 -Kind Agent
pwsh ./scripts/start-debug-workers.ps1 -Kind Agent -PythonWorkDirectory /absolute/path/agent-work
pwsh ./scripts/start-debug-workers.ps1 -All
pwsh ./scripts/start-debug-workers.ps1 -All -ServerUrl http://127.0.0.1:9091 -ControlPort 4791
```

`-Kind` 接受 `Transcoding`、`Clipping`、`Recording`、`Analytics` 或 `Agent`，`-All` 同时启动五种。HTTP 地址默认是 `http://127.0.0.1:9089`，可用 `-ServerUrl` 指定其他本机地址。控制通道连接 `127.0.0.1`，默认端口为 `4790`，可通过 `-ControlPort` 指定与服务端 `TranscodingControl:Port` 一致的端口。TCP 不启用 TLS。

首次启动时输入管理员邮箱和密码。脚本按主站地址将邮箱和登录会话保存到 Git 忽略的 `.worker/` 下。后续启动自动复用有效会话，会话失效时会带上已保存的邮箱重新提示登录。

主站已有同名同类型的 `local-debug-<Kind>` 时，脚本会保留 Worker ID、轮换密钥并覆盖本地 `settings.json`。主站缺少对应登记时，脚本会创建一个。配置和缓存按 Server 地址和 Worker 类型存放在 Git 忽略的 `Artifacts/debug-workers/` 下。

按 Ctrl+C 停止本次启动的 Worker。主站保留登记并将节点显示为离线，下次启动会继续使用本地缓存目录。

## 发布

从仓库根目录执行：

```powershell
pwsh ./release.ps1 --version 1.2.3
pwsh ./release.ps1 -Runtime win-x64 --version 1.2.3
pwsh ./release.ps1 --all --version 1.2.3
```

默认目标为 `linux-x64`，还支持 `linux-arm64`、`win-x64`、`osx-x64`、`osx-arm64`。`--all` 发布全部平台，前端只构建一次；`--version` 可省略，指定时不修改项目文件。Bash 可使用 `./scripts/publish.sh linux-x64`。

产物目录为 `Artifacts/server/<version>/<runtime>/`，压缩包为 `Artifacts/server/<version>/server-<version>-<runtime>.zip`，解压后直接得到运行文件。程序自带 .NET 运行时；保留同目录的 `webui/` 和 `appsettings*.json`，FFmpeg 与 ffprobe 另行安装。

独立 Worker 使用 `pwsh ./release-worker.ps1 -Runtime win-x64 --version 1.2.3` 发布，支持同样的平台和 `--all` 参数。每个平台生成一个 `Artifacts/workers/<version>/workers-<version>-<runtime>.zip`，包内 `transcoding/`、`clip/`、`recording/`、`analytics/` 和 `agent/` 分别提供转码、切片、录像、[运营分析](Worker/Yohuke.LiveRecorder.Analytics.Worker/README.md)及[Agent Worker](Worker/Yohuke.LiveRecorder.Agent.Worker/README.md) 的程序及部署说明。

每个 Worker 目录都随包提供 `start`、`stop`、`status`、`log` 和 `restart` 脚本。Windows 使用 `.bat`，例如在管理员终端运行 `.\restart.bat`。macOS 和 Linux 使用 `.sh`，例如运行 `sudo sh ./restart.sh`。`restart` 会等 `stop` 成功后执行 `start`。脚本将 `--config <path>` 等参数传给同目录的 Worker 程序。
Windows 的 `status.bat` 和 `log.bat` 会在命令返回后等待按键，便于双击运行时查看输出。

## 部署与配置

在发布目录运行，确保运行账户可以写入设置文件、数据目录和录像目录：

```sh
./Yohuke.LiveRecorder.Server --urls http://127.0.0.1:9089 --config /var/lib/live-recorder/settings.json
```

Windows 使用 `Yohuke.LiveRecorder.Server.exe`。首次启动会在终端输出安装令牌；安装向导配置管理员、MongoDB、存储目录及媒体工具。全新安装使用空数据库，恢复实例使用原数据库与已有管理员账号。

### 设置与数据

`--config` 指定设置文件，省略时使用可执行文件旁的 `settings.json`。数据与录像目录可放在不同磁盘；相对路径以设置文件所在目录为基准。

| 位置 | 内容 |
| --- | --- |
| `settings.json` | 存储路径和后台设置 |
| 数据目录 | `bootstrap.json`、安装令牌、`keys/`、`cache/`、`ai/snapshots/` |
| 录像目录 | 按主播和场次保存的录像、弹幕、分析、切片，以及 `.derived/`、`.work/`、`.trash/` |
| MongoDB | 网站账号、B 站账号、直播间、录像索引和任务 |

默认数据目录为设置文件旁的 `Data/`，录像目录为 `Data/records/`。SMTP、OAuth、AI 接入、注册权限、带宽和保留期限均在后台设置。OAuth 回调为 `https://你的域名/oauth/callback/提供方标识`；邮件找回密码还需配置站点公开地址和 SMTP。

任务日志保留期限位于「设置 → 媒体与存储 → 保留时间」，对应 `settings.json` 的 `taskLogRetentionDays`，默认 `7`，允许 `0` 至 `3650`，`0` 表示长期保留。通过后台保存后无需重启，按日志原接收时间或历史录像结束时间应用于尚存日志；任务记录不随日志过期删除，已清理的日志无法恢复。

### 反向代理与系统服务

对外提供 HTTPS，转发原始 `Host`、`X-Forwarded-For` 和 `X-Forwarded-Proto`，并支持 `/hubs/status` 的 WebSocket 连接。在服务端 `appsettings.json` 的 `KnownProxies` 数组中填写实际连接主站的代理 IP。

媒体路径 `/api/playback/`、`/api/clips/`、`/api/jobs/`、`/api/sessions/` 应关闭代理缓存和响应缓冲。Nginx 对应配置为 `proxy_cache off;` 与 `proxy_buffering off;`，保留鉴权 Cookie。

Linux systemd 示例：[live-recorder.service](https://github.com/Yohuke-no-Symphony/LiveRecorder-Neo/blob/main/Sources/deploy/live-recorder.service)。使用前创建运行账户，按实际部署位置修改工作目录、程序和设置路径。

### 备份、升级与迁移

备份 `settings.json`、数据目录、录像目录和 MongoDB。数据目录中的 `keys/` 用于解密凭据，必须一并保留；Windows 还需保留原运行账户的 DPAPI 密钥环境。

升级前停止服务，用新版本替换程序文件，保留原设置与数据。迁移或修改存储路径时，先停止录制与服务，复制文件、修改 `settings.json`，再启动；程序不会自动移动录像。设置文件丢失时在安装页选择「恢复实例」，连接原数据库并使用原管理员登录。

主站在启动或恢复实例时检查 MongoDB 中的数据版本，业务入口在所需迁移通过核验后开放。迁移失败时查看启动日志，处理原因后重启，主站从最近提交的断点继续。若需要回退，停服后将旧程序和升级前同一批次的设置、数据目录、录像目录及 MongoDB 一起恢复。

用户头像保存在实例数据目录的 `avatars/` 下，随该目录一起备份。首次升级到数据版本 `0.2` 时，主站会将账号正在使用的 MongoDB 缓存头像搬到此目录并保留原头像 URL。

旧版 `--DataDirectory` 和 `LIVE_RECORDER_DATA_DIR` 已停用，改用 `--config`。旧数据目录中的 `bootstrap.json`、安装令牌和 `keys/` 原样保留，旧 `Data/settings.json` 或数据库全局设置可在恢复时导入。

## 独立桌面版调试

在 Windows x64 或 Apple Silicon macOS 安装 PowerShell 7、对应架构的 .NET 10 SDK、Node.js 和 pnpm。首次准备或更改 WebUI 后，在仓库根目录执行：

```powershell
pwsh ./debug-build.ps1
```

用 Rider 打开 `Sources/Yohuke.LiveRecorder.sln`，选择 Debug 构建和 `Yohuke.LiveRecorder.Standalone: 桌面启动器` 运行配置，然后启动调试。首次选择一个用于调试的空数据目录。也可以在运行配置添加 `--config "<数据目录>/settings.json"`。调试版独立记忆上次选择的目录。

要重新验证首次启动向导，先正常退出调试版，再从仓库根目录运行清除命令。下次启动时省略 `--config`，即可重新选择空目录或已有实例。

```powershell
pwsh ./scripts/debug-clear-standalone-install.ps1
```

命令将当前用户的 `Yohuke.LiveRecorder/Standalone.Debug/active.json` 原样改名为同目录的 `active.json.<唯一标识>.bak`，包含上次选择的目录和已有的迁移回执指针。加上 `-WhatIf` 可以预览。需要恢复时，退出调试版，将输出所指的备份改回 `active.json`。

首次联网时可以从仓库根目录运行 `pwsh ./install-dependency.ps1`，单独准备当前平台的发布依赖。用 `-Runtime win-x64` 预下载其他平台，或用 `-Component Python`、`-Component MongoDB` 单独准备一个组件。下载文件按 SHA-256 校验并保存在 `.dependency/`，后续调试和发布命中缓存即可离线复用这些文件。

调试脚本复用发布清单及下载缓存，准备本机 MongoDB、数据库工具、FFmpeg、Python 和 WebUI。Windows 缺少 WebView2 时会使用已校验的离线安装器补装。之后每次构建桌面项目，MSBuild 会同步 ServerHost、五种 Worker、调试符号和已生成的网页资源。在 Rider 的「附加到进程」中选择 `Yohuke.LiveRecorder.Standalone.ServerHost` 或相应的 `ylr-*-worker` 即可调试子进程。

## 独立桌面版发布

在 macOS 安装 PowerShell 7、.NET 10 SDK、Node.js、pnpm 和 NSIS 3 后，可以从仓库根目录运行以下命令。macOS 默认构建两个目标，Windows 默认构建 Windows x64 安装包。

```powershell
pwsh ./release-standalone.ps1
pwsh ./release-standalone.ps1 -All -Version 1.2.3
pwsh ./release-standalone.ps1 -RuntimeIdentifier win-x64 -NsisPath "/path to NSIS/makensis" -Version 1.2.3
pwsh ./release-standalone.ps1 -RuntimeIdentifier osx-arm64 -Version 1.2.3
```

`-Runtime` 是 `-RuntimeIdentifier` 的兼容别名。Windows x64 安装程序可在 macOS 或 Windows 构建，脚本自动查找 NSIS，也可以通过 `-NsisPath` 指定编译器。安装程序按当前用户安装，检测到系统缺少 WebView2 时调用包内离线安装程序。macOS arm64 磁盘映像需在 macOS 构建，默认使用临时签名。传入 `-MacCodeSignIdentity` 可使用本机 Developer ID Application 证书。当前 MongoDB 版本面向 Windows 11 x64 与 macOS 15 及以上的 Apple Silicon 设备。

产物位于 `Artifacts/standalone/<版本>/`，文件名为 `standalone-<版本>-win-x64-setup.exe` 和 `standalone-<版本>-osx-arm64.dmg`。发布脚本按清单下载并校验依赖，之后可复用本地缓存。MongoDB 缓存位于 `.dependency/mongodb/<版本>/<RID>/`。分发时，请在安装包下载位置提供第三方许可与对应源码的链接。[依赖清单](../scripts/standalone/dependencies.json) · [第三方许可与对应源码](../scripts/standalone/THIRD-PARTY.md)

## Agent 对话

管理员在「设置 → AI 设置」添加供应商，配置密钥、可用模型及每个模型的思考强度。直播标记使用管理员指定的模型与强度，Agent 可启用多个供应商。管理员给使用者授予 `agent.use` 后即可开始对话。Analytics Worker 构建运营报表和场次索引。Agent Worker 执行会话工具和 AI 直播标记，并测试模型连接。[Agent Worker 部署](Worker/Yohuke.LiveRecorder.Agent.Worker/README.md)

从主导航打开 Agent，可以输入时间范围、用 `@` 选择录像、主播、观众或自己的运营报表。输入框的模型弹层可以切换本轮模型与思考强度。已提交的回合沿用提交时的选择。工具按账号权限读取录播和已落盘的直播事件。图表和数据文件随会话保存，回答可以链接到回放时间或具体弹幕。

在对话中指定运营日期、直播间和可选的观众 UID，Agent 会优先查找条件一致的已有报表。也可以选择「@ → 运营报表」直接指定一份。点击回答里的报表链接即可在对话中预览，再从预览打开完整页面。普通报表可从主导航的「运营报表」生成和查看。需要新建运营报表、切片或直播标记时，先在对话中确认操作参数。

左栏可以新建、打开、改名或删除会话。首次成功回答后会自动生成短标题。点击「分享会话」，选择已结束的截止回合，即可为截至该回合的问答和附件创建独立分享链接。同一会话可以发布多份快照，每条链接都可以单独复制或撤销。

默认只有具备 Agent 和这份快照所用数据权限的账号可以查看。发布时开启「允许无权限账号查看」后，持有链接的有效账号登录后都可以在卡片中阅读、预览和下载附件。打开图片预览后，右键点击图片即可使用浏览器的「复制图像」。

具备完整权限的账号可以点击「加入我的 Agent 记录」，在自己的副本中继续提问或发布新快照。再次加入会打开已有副本。作者撤销链接后，已加入的副本仍按接收者自身的数据权限访问。

编辑历史问题、重新生成和分支都会保留原对话。每个会话固定到领取它的 Agent Worker，文件工作区的位置可在节点配置中指定。

## 分布式转码

转码需要独立 Worker。主站通过 TCP 下发任务，Worker 通过 HTTP/HTTPS 下载原片、上传 HLS 成品，无需共享磁盘或连接 MongoDB。

1. 在「设置 → 转码」配置清晰度和默认档位，在「管理 → Worker → 转码」创建节点，保存节点 ID 与一次性 Secret。
2. 主站 `appsettings.json` 的 `TranscodingControl` 配置控制监听，默认启用、端口 `4790`、不启用 TLS。Worker 的控制地址必须可以 TCP 直连，修改监听设置后重启主站。
3. 在节点上运行 `ylr-tc-worker register`，填写网站地址、控制地址和凭据，再运行 `ylr-tc-worker run`。安装系统服务及 GPU 要求见 [Worker 部署说明](https://github.com/Yohuke-no-Symphony/LiveRecorder-Neo/blob/main/Sources/Worker/Yohuke.LiveRecorder.Transcoding.Worker/README.md)。

控制通道启用 TLS 时，主站配置包含私钥的 PFX 证书，Worker 的 `ControlUseTls` 与主站 `UseTls` 保持一致；PFX 密码可通过 `TranscodingControl__CertificatePassword` 设置。控制端口与网站 HTTPS 端口分别配置。

新录播结束后自动排队，历史录播需手动发起。原片保留，转码未完成或失败时回退原画；修改档位不会自动重转历史录像。成品保存在录像目录的 `.derived/`。

## 录制场次

录制场次在下播后先等待同场重连；期限内恢复或切换采集节点继续同一场。录像在持续离线达到 `SessionGraceMinutes` 或持续无有效音视频达到 `StreamDisconnectTimeoutMinutes` 后结束。节点交接和重启保留已经累计的等待时间。逻辑结束与归档补传完成分别判定。

在「管理 → 采集管理 → 采集目标」选择「仅录数据」，可以从下一场起只采集弹幕、礼物等直播事件。仅录数据场次按开关播状态和同场重连宽限结束。使用分布式录制时，负责该房间的节点须支持录制协议 v3，或先完成节点交接。

「采集管理 → 采集设置」统一设置平台采集账号、Worker 和采集频率。「批量采集」菜单可为所有已启用的主播采集全部类型，也可只采集粉丝数、粉丝牌、大航海或投稿视频。主播采集任务弹窗中的「立即采集」只针对当前主播。

粉丝数、投稿视频、大航海和直播期间的大航海补采可分别定时。点击计划旁的「编辑」可输入五字段 Cron 表达式，也可用可视化控件选择星期和时间段。例如 `0 8,20 * * *` 表示每天 08:00、20:00 采集，`*/15 18-21 * * 1-5` 表示工作日 18:00 至 21:45 每 15 分钟采集。计划按站点时区执行。升级后已有配置沿用固定间隔，可逐项切换。

有采集管理权限的用户可在「后台任务 → 采集任务」按类型查看进度，点击阶段查看计数和失败原因。「投稿视频」先更新目录，再逐个记录播放量、点赞数、投币数、收藏量和平台评论总数。打开全局「采集投稿评论」后，同一任务还会归档可见的一级评论和楼中楼回复。升级时，主播原有的目录或指标自动采集开关只要有一项开启，就会继续自动采集投稿视频。

从档案库选择主播后，「总览」可按最近 7、30 或 90 个本地日查看直播及平台数据。在「直播场次」点击封面卡片可打开单场分析，只有档案查看权限时则打开事件详情。卡片菜单的「查看档案」可查看原始事件并下载 TXT。具备 Agent 使用权限的账号可让 Agent 读取同一范围的档案。

录像到期、手动删除录像或彻底清除已回收的录像，都会保留场次事件、档案封面与单场分析。「查看直播档案」和「删除直播档案」同时授权后，可多选已结束的场次，将其档案移入回收站。移入回收站的档案可恢复，也可彻底清除。粉丝牌、大航海和投稿数据可在对应标签页按主播清空，或永久删除所选日期以前采集的数据。所选当天保留。管理员可在磁盘页查看档案文件、数据库及其索引占用。

数据版本 `0.7` 会回填已有场次，并将旧回收站中仍存在的事件纳入档案库。`0.8` 将场次和平台快照查看授权合并为「查看直播档案」，旧场次清理授权沿用为「删除直播档案」。请将录像目录和 MongoDB 一并备份。

## 测试

从仓库根目录按改动选择测试项目：

```sh
dotnet test Sources/Tests/Server/Yohuke.LiveRecorder.Tests.csproj
dotnet test Sources/Tests/Media/Yohuke.LiveRecorder.Media.Tests.csproj
dotnet test Sources/Tests/AI/Yohuke.LiveRecorder.AI.Tests.csproj
dotnet test Sources/Tests/TranscodingWorker/Yohuke.LiveRecorder.Transcoding.Worker.Tests.csproj
```

`Identity`、`Http`、`Grouping` 和 `Recording` 集成测试需要独立 MongoDB 实例，通过 `LIVE_RECORDER_TEST_MONGO` 指定连接；每次使用随机数据库名。例如：

```sh
LIVE_RECORDER_TEST_MONGO=mongodb://127.0.0.1:27017 dotnet test Sources/Tests/Http/Yohuke.LiveRecorder.Http.Tests.csproj
```

运行普通录制测试时，使用 `--filter 'FullyQualifiedName!~RecordingPressureTests'` 排除压力测试。需要压力验收时，设置 `LIVE_RECORDER_STRESS=1`，筛选 `FullyQualifiedName~RecordingPressureTests`。

前端测试与构建：

```sh
cd Sources/WebUI
pnpm test
pnpm build
```
