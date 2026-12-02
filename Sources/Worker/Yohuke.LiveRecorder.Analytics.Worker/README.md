# 运营分析 Worker

运营分析节点从主站领取已归档场次，下载固定版本的弹幕事件，生成场次索引并回传主站。生成跨房间报表时，节点逐个读取这些索引版本，汇总所选日期和直播间的数据。分析节点同时处理模型分析、直播记录和受众偏好任务，共用任务并发上限。节点可和主站部署在同一台机器或独立部署。节点通过现有 TCP 控制通道和 HTTP 文件接口与主站连接，发布包包含 .NET 运行时。

## 部署

解压发布包 `workers-<版本>-<平台>.zip`，进入 `analytics/`。在主站「管理 → Worker → 运营分析」创建节点，保存节点 ID 和访问密钥。在程序目录运行以下命令。

```sh
chmod +x ./ylr-analytics-worker
./ylr-analytics-worker register
./ylr-analytics-worker run
```

Windows 使用 `.\ylr-analytics-worker.exe`。注册向导填写主站 HTTP 地址、TCP 控制地址、TLS 设置、节点凭据和可写的临时目录。TCP 默认端口为 `4790`。

也可复制 `settings.example.json` 为 `settings.json` 并填写对应值。`Configuration.TempDirectory` 使用绝对路径。用 `config` 修改并发、临时空间上限、磁盘预留和传输限速，并发默认 1，限速单位为字节每秒，`0` 表示不限速。要使用其它配置文件，在命令中添加 `--config <path>`。

## 任务与临时文件

分析节点在临时目录保存当前任务的数据，任务结束即清理。重启或换节点后，主站按租约重新派发未发布的索引和报表任务。节点配置变更后由主站下发，新任务采用最新版本。

原 AI 节点升级为分析节点后，用新版 `ylr-analytics-worker` 和原来的 `--config` 路径启动，保留节点 ID、密钥、临时目录以及同路径的 `.ai-checkpoints.json`。程序按原有日志恢复已知模型响应，避免重复计费。

## 系统服务

使用固定程序和配置目录，在管理员终端运行以下命令。Windows 下去掉 `sudo`。

```sh
sudo ./ylr-analytics-worker install --config /absolute/path/settings.json
sudo ./ylr-analytics-worker enable
sudo ./ylr-analytics-worker start
```

使用 `status`、`log`、`stop` 或 `uninstall` 检查和管理服务。Linux 与 Windows 服务名为 `yohuke-live-recorder-analytics-worker`，macOS LaunchDaemon 标签为 `com.yohuke.live-recorder.analytics-worker`。

## 从源码发布

仓库根目录执行 `pwsh ./release-worker.ps1 -Runtime linux-x64 --version 1.2.3`。统一发布包的 `analytics/` 包含程序、配置示例和部署说明。
