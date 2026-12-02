# Agent Worker

Agent 节点从主站领取会话任务，通过当前租约访问数据、执行离线工具并上传文件。节点也执行 AI 直播记录和模型连接测试，需要访问主站和配置的模型服务。对话中可按权限查询单场分析、生成运营报表，并引用回放时间或具体弹幕。每个节点使用独立的登记凭据。

## 运行

在主站「管理 → Worker → Agent」创建节点并保存 ID 和密钥。独立发布包的 `agent/` 目录包含 Agent 程序、配置示例及本文档。使用具备工作目录读写权限的专用服务账号运行。

```sh
./ylr-agent-worker register
./ylr-agent-worker run
```

Windows 使用 `ylr-agent-worker.exe`。注册或使用 `config` 设置主站地址、TCP 控制端口、最大并发数、预留磁盘空间以及 Python 工作目录。TCP 默认端口为 4790。可以通过 `--config <path>` 指定配置文件。

仅更新工作目录可直接执行 `ylr-agent-worker config --python-work-directory <绝对路径>`。已登记节点会把此设置同步到主站。

`Configuration.MaxCacheBytes` 控制直播标记检查点的缓存上限，默认 20 GiB。达到上限时，节点暂停领取新的直播标记任务，对话和 Python 工作区仍可使用。

独立 Worker 和桌面安装包均附带目标平台的 CPython、pandas、NumPy 和 Matplotlib。将整个 `agent/` 目录部署在节点上，`PythonExecutable` 留空即可使用随包解释器。Linux 的隔离执行还需安装 bubblewrap。通过注册向导、主站节点配置或 `Configuration.PythonWorkDirectory` 指定可持久保存的绝对路径。更换工作目录时应在任务结束后迁移原目录的内容。

可用 `install`、`enable`、`start`、`status`、`log`、`stop` 和 `uninstall` 管理服务。Linux 和 macOS 先用专用普通账号完成注册，再以管理员权限运行 `install --config <已注册的配置路径>`。服务使用配置文件的所属账号，安装时会以该账号检查配置和工作区的访问权限。Windows 服务使用独立虚拟账号 `NT SERVICE\yohuke-live-recorder-agent-worker`。建议将配置文件放在节点独用的子目录，安装器会授权该虚拟账号更新配置、写入此节点的工作区。
