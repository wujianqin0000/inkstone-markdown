# 墨阅 Markdown

<img src="assets/brand/inkstone-logo.png" width="112" alt="墨阅 Logo" />

面向 Windows 10/11 x64 的本地 Markdown 阅读、编辑与导出工具。支持源码与实时预览、数学公式、Mermaid，以及 HTML、PDF、可编辑 Word 导出。

[下载安装包](https://github.com/wujianqin0000/inkstone-markdown/releases/latest) · [全部版本](https://github.com/wujianqin0000/inkstone-markdown/releases) · [使用说明](docs/使用说明.txt)

## 安装和使用

从 Releases 下载并运行 `Inkstone-1.0.3-Setup-x64.exe`。本地构建的对应文件为 `dist/墨阅Markdown-1.0.3-安装程序.exe`。默认安装到当前用户的 `%LOCALAPPDATA%\Programs\Inkstone`，提供桌面和开始菜单快捷方式。完整安装包约 390 MiB，包含 .NET 运行时、Pandoc 和微软 WebView2 离线安装程序；已有 WebView2 时会跳过该组件安装。

安装完成后，可右键 `.md` 文件，选择“打开方式”并将“墨阅 Markdown”设为默认程序。也可以在软件中打开文件或拖入文件。

- 默认以阅读模式打开，正文占满阅读区。点击上方“编辑”或按 `F2`，切换到左侧源码、右侧预览；新建文档直接进入编辑模式。
- 切回阅读模式时保留未保存的修改和撤销记录。阅读模式可查找正文，编辑模式查找源码；目录栏可跳转标题。
- `Ctrl+S` 保存，`Ctrl+Shift+S` 另存为；支持撤销、重做、查找、缩放和未保存提醒。
- HTML 为单个文件，已获取的图片、公式字体及流程图均嵌入文件，可离线分享。
- PDF 默认 A4，可选横向或纵向，适配代码换行、表格和图片。
- Word 正文、标题、表格及支持的数学公式可编辑；Mermaid 作为图片保留。
- 本地处理不上传文档；网络图片仅在读取资源时联网。缺失资源或转换问题会明确提示。

Word 分页和字体与浏览器可能不同。支持常用 Markdown 和 LaTeX 数学语法；任意 HTML、脚本、完整 LaTeX 文档和自定义宏包不作为可执行内容处理。文档上限 32 MB，单张图片上限 20 MB。GBK、UTF-8（含 BOM）及 UTF-16 文件的保存已做往返验证。

## 更新

使用“更新 → 检查更新”，默认从本仓库的最新 Release 检查版本、下载校验并启动安装。也可保存自定义 HTTPS 更新清单地址；既有设置会保留。校验失败、无效清单和版本降级均会被阻止。更新前提示保存文档，覆盖安装保留个人文档和设置。

官方更新清单：`https://github.com/wujianqin0000/inkstone-markdown/releases/latest/download/update.json`。1.0.1 及更早的本地版本可手动填入该地址，或直接运行新版安装包升级。

设置和浏览器缓存位于 `%LOCALAPPDATA%\Inkstone\Data`，与程序安装目录分开。卸载保留该数据目录、额外的个人文件，以及改过的示例文档。

发布新版的步骤和清单格式见 [更新发布说明](docs/更新发布说明.md)。

## 从源码构建

开发环境需要 Windows x64、.NET SDK 10.0.301、Node.js 24 和 PowerShell 7。终端用户不需要这些开发工具，也不需要安装 Pandoc、Node.js 或 Microsoft Word。

```powershell
pwsh -File scripts/build.ps1 -Version 1.0.3
```

脚本根据 `package-lock.json` 安装前端依赖，下载固定版本 Pandoc、NuGet 依赖和微软 WebView2 离线运行环境，再构建独立运行的应用及安装程序。Pandoc 校验值和 WebView2 数字签名在构建时检查。`dist/build-receipt.json` 记录安装包的 SHA-256。

已准备好依赖时，可以只运行 `scripts/package.ps1`。安装程序和卸载程序由 Windows 自带的 .NET Framework 编译器构建，采用当前用户安装，不强行修改 Windows 的默认文件打开设置。

## 验证

服务层验证使用本地 HTTP 测试服务器，不依赖在线更新站点，也不会执行测试下载包。附加 `--https` 可增加一次真实 HTTPS 通信检查。

```powershell
node scripts/dotnet.mjs restore tests/Inkstone.Checks/Inkstone.Checks.csproj --configfile NuGet.Config --source tools/nuget -r win-x64
node scripts/dotnet.mjs run --project tests/Inkstone.Checks/Inkstone.Checks.csproj --no-restore -r win-x64 -c Release -- artifacts/service-checks
```

应用集成验证使用 `scripts/verify-app.mjs`；安装升级验证使用 `scripts/verify-installer.mjs`。安装升级验证只写入项目的隔离目录，并通过 `--no-register` 禁用系统文件关联与快捷方式。`--verify` 是验收入口，完成后自动退出，正常使用不需要这些参数。

阅读/编辑模式的实际窗口验证使用 `node scripts/verify-modes.mjs artifacts/ModePreview/Inkstone.exe`。测试证据与未覆盖环境见 [验收记录](docs/验收记录.md)。

## 项目结构

| 目录 | 内容 |
| --- | --- |
| `src/Inkstone` | WPF 窗口、预览桥接、文件、导出和更新服务 |
| `web` | Markdown、公式、流程图渲染和打印样式 |
| `installer` | 安装、覆盖升级、卸载与文件关联 |
| `scripts` | 下载依赖、构建、打包和集成验证 |
| `samples` | 使用说明、综合验收及异常提示样例 |
| `tests` | 保存、图片和更新服务的集成检查 |

第三方组件及许可见 `THIRD-PARTY-NOTICES.txt` 和安装目录 `Web/third-party-licenses.txt`。Pandoc 为独立可执行文件，随附版权声明及对应源代码链接。
