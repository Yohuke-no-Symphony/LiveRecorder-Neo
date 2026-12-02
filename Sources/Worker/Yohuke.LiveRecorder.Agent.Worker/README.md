# Agent Worker

Agent 节点从主站领取会话任务，通过当前租约访问数据、执行离线工具并上传文件。节点也执行 AI 直播记录和模型连接测试，需要访问主站和配置的模型服务。对话中可按权限查询单场分析、生成运营报表，并引用回放时间或具体弹幕。每个节点使用独立的登记凭据。

## 运行

在主站「管理 → Worker → Agent」创建节点并保存 ID 和密钥。独立发布包的 `agent/` 目录包含 Agent 程序、配置示例及本文档。前台运行使用当前登录账户，需要对工作目录有读写权限。

```sh
./ylr-agent-worker register
./ylr-agent-worker run
```

Windows 使用 `ylr-agent-worker.exe`。注册或使用 `config` 设置主站地址、TCP 控制端口、最大并发数、预留磁盘空间以及 Python 工作目录。TCP 默认端口为 4790。可以通过 `--config <path>` 指定配置文件。

仅更新工作目录可直接执行 `ylr-agent-worker config --python-work-directory <绝对路径>`。已登记节点会把此设置同步到主站。

`Configuration.MaxCacheBytes` 控制直播标记检查点的缓存上限，默认 20 GiB。达到上限时，节点暂停领取新的直播标记任务，对话和 Python 工作区仍可使用。

独立 Worker 和桌面安装包均附带目标平台的 CPython、pandas、NumPy 和 Matplotlib。将整个 `agent/` 目录部署在节点上，`PythonExecutable` 留空即可使用随包解释器。Windows、macOS 和 Linux 均以 Worker 的运行账户在会话工作目录中直接启动 Python，脚本使用该账户的系统访问权限。通过注册向导、主站节点配置或 `Configuration.PythonWorkDirectory` 指定可持久保存的绝对路径。更换工作目录时应在任务结束后迁移原目录的内容。

## 系统服务

可用 `install`、`enable`、`start`、`status`、`log`、`stop` 和 `uninstall` 管理服务。Linux 和 macOS 先用专用普通账号完成注册，再以管理员权限运行 `install --config <已注册的配置路径>`。服务使用配置文件的所属账号，安装时会以该账号检查配置和工作区的访问权限。

Windows 下先完成注册，再在管理员 PowerShell 运行 `.\ylr-agent-worker.exe install`。服务使用该 PowerShell 的 Windows 账户。安装时输入该账户的 Windows 密码，终端会隐藏输入。账户密码变更后，停止服务并再次运行 `install` 更新 Windows 保存的凭据。

Windows 也可以运行 `.\ylr-agent-worker.exe install --virtual-account`，让服务使用内置虚拟账户 `NT SERVICE\yohuke-live-recorder-agent-worker`。安装器给该账户设置 Worker 程序、随包 Python、配置和此节点工作区的访问权限。若配置了外部 Python，虚拟账户还需要对解释器及运行时目录拥有读取和执行权限。切换账户前先停止服务，再使用同一程序和配置路径执行对应的 `install`，最后执行 `start`。首次安装后可用 `enable` 启用开机自启。
