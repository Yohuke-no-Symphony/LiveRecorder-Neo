<p align="center">
  <img src="Sources/WebUI/public/branding/yohuke-logo.png" width="112" alt="夜半录播图标" />
</p>

<h1 align="center">Yohuke Live Recorder</h1>

<p align="center">夜半录播 · B 站直播录制整理、数据复盘与切片</p>

<p align="center">
  <a href="#快速部署">快速部署</a> ·
  <a href="#功能">功能介绍</a> ·
  <a href="Sources/README.md">开发文档</a> ·
  <a href="Sources/Worker/Yohuke.LiveRecorder.Transcoding.Worker/README.md">转码节点</a> ·
  <a href="Sources/Worker/Yohuke.LiveRecorder.Clipping.Worker/README.md">切片节点</a> ·
  <a href="Sources/Worker/Yohuke.LiveRecorder.Recording.Worker/README.md">录像节点</a>
</p>

## 功能

- **直播录制**：监控开播、断线重连，多 B 站账号自动替补，保存视频与弹幕事件。
- **录播整理**：按主播和场次浏览，支持归组、拆分、修复、合并、回收站和自动清理。
- **在线回放**：边录边看、弹幕回放、清晰度切换、原片下载与切片导出。
- **分布式转码**：独立 Worker 支持 GPU 编码和多清晰度 HLS，保留原画。
- **分布式切片**：独立 Worker 按需下载关键帧范围，回传 MP4 成品后清理任务临时文件。
- **分布式录像**：节点采集视频和弹幕，主站断连时在本地继续录制，恢复后补传已归档内容。
- **直播记录**：导入 Danmu Neo 的 YAML 记录，校准时间，点击记录跳转播放。
- **统计分析**：查看弹幕、SC、礼物、大航海和在线人数，按时间筛选并导出 Excel。
- **Agent 对话** 可按时间、主播和观众查询录播，引用能跳转回放的弹幕，按账号权限查看直播分析、读取或生成运营报表。支持个人提示词、多轮历史和 Python 绘图。[Agent Worker 部署](Sources/Worker/Yohuke.LiveRecorder.Agent.Worker/README.md)
- **账号与权限**：网站账号与 B 站账号分开管理，支持邮箱注册、密码找回、OAuth 和用户权限；界面支持中文、英文和日文。

## WebUI
本项目支持现代化的WebUI查看录像、管理服务器。

### 录播库
> 直观便捷的媒体库式录像管理

![录播库](Screenshots/library.webp)

### 录像回放
> 直播数据全记录，添加编码worker更可以流畅回放正常直播，支持时间范围切片取回

![录像回放](Screenshots/playback.webp)

### 直播分析
> 直播运营工具，复盘数据轻松浏览，更支持excel导出，轻松处理数据

![直播分析](Screenshots/analytics.webp)
![直播分析](Screenshots/analytics2.webp)
![直播分析](Screenshots/analytics3.webp)
![直播分析](Screenshots/analytics4.webp)

### 账号管理
> 多录像账号批量管理，轻松登陆，账号下线自动替补，保证录播稳定

![账号管理](Screenshots/account.webp)
![账号管理](Screenshots/account2.webp)

### Streamer
> 主播账号轻松搜索关联，一键启用/停用

![Streamer](Screenshots/streamer.webp)
![Streamer](Screenshots/streamer2.webp)

### Worker
> 分布式内容处理和任务式分发，清晰管理

![Worker](Screenshots/worker.webp)
![Worker](Screenshots/worker2.webp)

## 快速部署

### 单机桌面版

Windows 11 x64 使用 `standalone-*-win-x64-setup.exe` 安装。macOS 15 及以上的 Apple Silicon 电脑打开 `standalone-*-osx-arm64.dmg`，将应用拖入 Applications 后启动。

首次打开时，选择一个空的数据目录，并勾选需要启动的本机 Worker。应用默认勾选录像、转码、切片、运营分析和 Agent。应用会准备自带的 MongoDB 和媒体工具，创建管理员，启动所选 Worker，并自动登录窗口内的录播库。默认网页地址为 `http://127.0.0.1:9089`。

在「设置 → Worker」中可以单独启动或停止本机 Worker，选择会保存在当前数据目录中。在桌面设置中也可以启用局域网访问、查看管理员凭据或迁移数据。

默认关闭主窗口时会询问是否退出。可以在「设置 → 应用 → 退出行为」选择每次询问、最小化到托盘或直接退出。最小化后录制和后台任务继续运行，通过托盘菜单的「显示主窗口」可以返回录播库。

恢复以前的安装时，选择原来的完整数据目录。跨 Windows 与 macOS 搬机前请正常退出应用，等数据库备份完成，再复制整个目录。目录中包含录像、数据库、Worker 检查点和恢复凭据所需的密钥。持有完整副本的人可以恢复管理员访问。

### 独立服务器

支持 Linux、Windows 和 macOS。发布包自带 .NET 运行时，运行时不需要 Node.js。

1. 准备 MongoDB 8.x、FFmpeg 和 ffprobe，将媒体工具加入 `PATH`，或在安装向导中填写绝对路径。
2. 从 [Releases](https://github.com/Yohuke-no-Symphony/LiveRecorder-Neo/releases/latest) 下载 `server-*.zip` 并解压。未提供的平台可按[开发文档](Sources/README.md#发布)自行构建。
3. 在解压目录启动服务：

   ```sh
   chmod +x ./Yohuke.LiveRecorder.Server
   ./Yohuke.LiveRecorder.Server --urls http://0.0.0.0:9089 --config ./settings.json
   ```

   Windows 跳过 `chmod`，使用 `.\Yohuke.LiveRecorder.Server.exe`，参数相同。

4. 访问 `http://服务器地址:9089`，填写终端输出的安装令牌，按向导创建管理员、选择数据与录像目录、连接 MongoDB。登录后添加 B 站账号和直播间，开启录制。

对外使用时配置 HTTPS 反向代理；代理设置、备份和迁移见[部署与配置](Sources/README.md#部署与配置)。


## 许可证

[GPL-3.0](LICENSE)。第三方 FLV 组件说明见 [NOTICE](Sources/ThirdParty/BililiveRecorder.Flv/NOTICE)。
