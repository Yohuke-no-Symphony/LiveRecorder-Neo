# 独立桌面版第三方组件

Windows 版本的许可文件位于安装目录，macOS 版本的许可文件位于应用包的 Contents/Resources。

Avalonia 和 Avalonia.Controls.WebView 使用 MIT 许可。安装目录的 licenses 文件夹包含 Avalonia、.NET、ASP.NET Core、SkiaSharp 和 HarfBuzzSharp 的适用许可与声明。[Avalonia 源码](https://github.com/AvaloniaUI/Avalonia) · [WebView 源码](https://github.com/AvaloniaUI/Avalonia.Controls.WebView) · [.NET 源码](https://github.com/dotnet/runtime)

Avalonia.Fonts.Inter 中的 Inter 3.019 字体使用 SIL Open Font License 1.1。Material.Icons 与 Material.Icons.Avalonia 的代码使用 MIT 许可，图形来自 Pictogrammers 的 Material Design Icons。对应声明和 Apache 2.0 文本随包位于 `licenses/`。[Inter 字体对应源码](https://github.com/rsms/inter/tree/0a5106e0b) · [Material.Icons 对应源码](https://github.com/SKProCH/Material.Icons/tree/1d6a5fe9b15d7489212f79e1d16d05e61b7166ad) · [Pictogrammers 图标许可](https://pictogrammers.com/docs/general/license/)

Agent Worker 包含 CPython 3.12 和用于绘图、分析的 Python 包。Python 发行包保留解释器的 LICENSE，各 wheel 的许可随对应的 `.dist-info` 目录分发。[CPython 对应源码](https://github.com/python/cpython/tree/v3.12.12) · [可再分发的 Python 构建](https://github.com/astral-sh/python-build-standalone/releases/tag/20251014) · [平台和依赖版本清单](agent-python.json)

MongoDB Community Server 8.0.38 由 MongoDB, Inc. 提供，使用 Server Side Public License v1。安装目录的 `licenses/mongodb/` 含发行包的许可和第三方声明。[8.0.38 对应源码](https://github.com/mongodb/mongo/tree/b2f7afe3a6838999fd375c7a7ea678189f795568) · [下载源码归档](https://codeload.github.com/mongodb/mongo/tar.gz/refs/tags/r8.0.38) · [SSPL](https://www.mongodb.com/legal/licensing/server-side-public-license)

MongoDB Database Tools 100.15.0 提供 mongodump 和 mongorestore，使用 Apache License 2.0。许可和第三方声明在 `licenses/database-tools/`。[100.15.0 对应源码](https://github.com/mongodb/mongo-tools/tree/100.15.0)

FFmpeg 9.1 和 ffprobe 9.1 使用启用 GPL 的构建，随包提供 GPL v3 许可。Windows 包在 `licenses/ffmpeg/README.txt` 记录编译选项，macOS 由 Martin Riedl 提供 arm64 构建。[FFmpeg 9.1 源码](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz) · [Windows 构建对应提交](https://github.com/FFmpeg/FFmpeg/commit/74e4393595) · [Windows 构建发布](https://github.com/GyanD/codexffmpeg/releases/tag/9.1) · [macOS 构建脚本](https://git.martin-riedl.de/ffmpeg/build-script) · [macOS 对应库和编译选项](https://ffmpeg.martin-riedl.de/download/macos/arm64/1795207104_9.1/versions.txt)

Windows 安装程序附带微软官方 Microsoft Edge WebView2 Evergreen 离线安装程序，并为 mongod 提供 Microsoft Visual C++ 14.51.36231 x64 可再分发运行库。[WebView2 下载及许可](https://developer.microsoft.com/en-us/microsoft-edge/webview2/) · [WebView2 分发说明](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution) · [Visual C++ 可再分发文件](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files)

BililiveRecorder.Flv 的许可和声明在 `licenses/BililiveRecorder.Flv-LICENSE.txt` 和 `licenses/BililiveRecorder.Flv-NOTICE.txt`。[BililiveRecorder 项目](https://github.com/BililiveRecorder/BililiveRecorder)
