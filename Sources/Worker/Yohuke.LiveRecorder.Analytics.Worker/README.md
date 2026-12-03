# 运营分析 Worker

运营分析节点从主站领取已归档场次，下载固定版本的弹幕事件，生成场次索引并回传主站。生成跨房间报表时，节点逐个读取这些索引版本，汇总所选日期和直播间的数据。节点可和主站部署在同一台机器或独立部署。节点通过现有 TCP 控制通道和 HTTP 文件接口与主站连接，发布包包含 .NET 运行时。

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

在「管理设置 → 运营分析 → 粉丝牌采集」选择采集节点与请求账号。采集节点须能访问 B 站直播 API。每次领取一个观众 UID，通过租约获取所选账号的临时请求凭证，读取公开勋章墙并将可见条目回传主站。全站请求间隔、平台冷却和历史快照由主站管理。

新版运营分析节点也会读取已启用监控房间的公开大航海陪伴榜。这类任务无需 B 站账号，与粉丝牌采集共享请求间隔和平台冷却。主站默认每 24 小时安排一次，开始录制时触发，录制中每小时更新。运营报表使用创建时已取得的快照。

节点支持分别领取主播粉丝数、公开视频目录和视频累计指标。粉丝数和单视频指标使用公开请求；视频目录仅在领取相应租约后取得主站选定的 B 站账号凭据，WBI 取键请求不会携带该凭据。WBI 取键与目录请求均遵守请求间隔和租约期限。粉丝牌、大航海和主站指标按队列轮转，平台限流与失败原因写入节点日志。点赞、投币、收藏分别保存，无法据此计算精确的一键三连次数。

AI 直播记录和模型连接测试由 [Agent Worker](../Yohuke.LiveRecorder.Agent.Worker/README.md) 执行。升级前先让旧节点完成在途的模型请求，并保留原节点配置和旁边的 `.ai-checkpoints.json`。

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
