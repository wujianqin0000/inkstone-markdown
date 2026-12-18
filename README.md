# 墨阅 Markdown

<img src="assets/brand/inkstone-logo.png" width="112" alt="墨阅 Logo" />

面向 Windows 10/11 x64 的免费 Markdown 阅读、编辑与导出工具，无需注册或登录。支持源码与实时预览、数学公式、Mermaid，以及 HTML、PDF、可编辑 Word 导出。

[软件下载官网](https://wujianqin0000.github.io/inkstone-markdown/) · [下载安装包](https://github.com/wujianqin0000/inkstone-markdown/releases/latest) · [全部版本](https://github.com/wujianqin0000/inkstone-markdown/releases) · [使用说明](docs/使用说明.txt)

## 安装和使用

从 Releases 下载并运行 `Inkstone-1.0.14-Setup-x64.exe`。使用约 223 KiB 的在线安装器，安装时下载约 3.2 MiB 核心包，核心文件约 7.9 MiB；默认安装到当前用户的 `%LOCALAPPDATA%\Programs\Inkstone`，提供桌面和开始菜单快捷方式。

- 优先复用已有兼容的 .NET 10 和 WebView2；缺少时首次启动联网准备完整运行环境。
- Word 转换器在首次导出 Word 时下载，继续使用原 Pandoc 3.14 引擎；HTML/PDF 不下载它。
- 大组件使用 2～4 个连接下载，支持断点续传和自动重试；服务器响应不可靠时回退单连接，校验通过后才启用。
- 已准备的组件可离线使用，成功后清除重复压缩包和分块缓存。实际磁盘占用还包括运行环境、Word 组件、浏览器数据和文档。

首次安装或首次使用缺少组件的功能需要联网。完整离线构建路径仍保留，可使用 `scripts/package.ps1` 构建；在线构建使用 `scripts/package.ps1 -Online`。体积明细与构建方式见 [按需安装说明](docs/按需安装说明.md)。

安装完成后，可右键 `.md` 文件，选择“打开方式”并将“墨阅 Markdown”设为默认程序。也可以在启动页打开、新建或拖入文档。按 `F2` 切换阅读与编辑，点击“导出”选择 HTML、PDF 或 Word。

安装程序默认勾选“安装后尝试设为 .md 默认程序”。勾选后先尝试常规首选关联，并查询 Windows 实际默认程序；成功时不打开设置，失败时再引导系统确认，取消勾选则跳过。软件菜单栏右侧保留“设为 .md 默认程序”按钮，已是默认时隐藏，否则显示；点击后同样检查实际结果，从系统设置返回软件会重新检查。Windows 10 可能需要进入“按文件类型指定默认应用”。不会修改受保护的 `UserChoice` 或其校验值；静默或隔离安装不主动设置默认程序。

- 默认以阅读模式打开，正文占满阅读区。点击上方“编辑”或按 `F2`，切换到左侧源码、右侧预览；新建文档直接进入编辑模式。
- 切回阅读模式时保留未保存的修改和撤销记录。阅读模式可查找正文，编辑模式查找源码；目录栏可跳转标题。
- 1.0.4 支持源码与预览双向滚动，按段落和逻辑行定位；大文档在后台解析，连续输入只更新最新内容，复用未改变的段落和图表。
- `Ctrl+S` 保存，`Ctrl+Shift+S` 另存为；支持撤销、重做、查找、缩放和未保存提醒。
- HTML 为单个文件，已获取的图片、公式字体及流程图均嵌入文件，可离线分享。
- PDF 默认 A4，可选横向或纵向，适配代码换行、表格和图片。
- Word 正文、标题、表格及支持的数学公式可编辑；Mermaid 作为图片保留。
- 阅读、编辑和保存均在本地完成。生成网页链接会上传渲染后的正文和图片，读取网络图片时也需要联网。缺失资源或转换问题会明确提示。

Word 分页和字体与浏览器可能不同。支持常用 Markdown 和 LaTeX 数学语法；任意 HTML、脚本、完整 LaTeX 文档和自定义宏包不作为可执行内容处理。文档上限 32 MB，单张图片上限 20 MB。GBK、UTF-8（含 BOM）及 UTF-16 文件的保存已做往返验证。

编辑模式可通过 `Ctrl+V`、右键或“编辑 → 粘贴”插入剪贴板截图，兼容 PNG 和 Windows 位图格式。1.0.10 生成的旧版附件仍保存在文档旁的 `文件名.md.assets` 文件夹，并插入相对引用；请将 Markdown 和附件文件夹一起移动或分享。另存到其他目录会复制粘贴的图片，保留原文档和图片。支持单步撤销/重做，预览及三种格式导出沿用本地图片处理。

1.0.11 支持在未保存的文档中直接粘贴、预览截图。新粘贴的 PNG 保存为 Markdown 内的 Base64 数据，离线可用，不上传也不创建附件文件夹。墨阅编辑器显示短标记，复制源码时带上完整图片数据。旧文档的相对图片路径和网络链接继续按原有方式处理。嵌入后图片约增加三分之一的编码体积，文档总大小上限为 32 MB。部分其他阅读器不支持内嵌图片。

### 生成网页链接

点击工具栏“分享”，选择期限后点击“生成并复制链接”。墨阅将当前预览内容转换成 HTML，嵌入能读取的图片、公式和流程图，上传到 [DropHTML](https://drophtml.page/docs/deploy)。接收方用浏览器即可阅读，无需安装墨阅。分享不会要求先保存，也不会改动原稿。没有图片的文档同样可以分享。

网页包含当前正文及未保存的修改，链接可公开访问和转发。请先检查正文、链接和图片中是否有敏感信息。匿名链接不会保存在墨阅中，关闭窗口前请复制。上传中断时，已发出的请求仍可能生成网页。

网页分享免费，收发双方均无需登录。可选 1 天、3 天或 7 天（默认）。需要长期保留时可直接导出本地 HTML 文件。实际期限以服务响应为准，详见[服务限制](https://drophtml.page/docs/limits)。超过 10 MB 的网页将自动打包为包含 index.html 的 ZIP，程序限制压缩包不超过 25 MB、解压后不超过 100 MB。

### 转存旧版文档

1.0.11 生成的图片外链版 Markdown 仍可打开。图片可用时，点击文档上方的“转存为本地文档”可另存为内嵌图片的单文件文档。请保留原稿、分享版首行和链接中的校验标记。已过期的图片需要发送方提供原稿。

## 更新

1.0.14 编辑时单击右侧预览，左侧会定位并高亮对应源码。高亮约两秒后淡出，原有光标和选区保持不变。

1.0.13 优化长文档连续输入与实时预览，增加打开和新建文档的启动页，合并 HTML、PDF、Word 导出入口，无标题时自动隐藏目录。

1.0.12 新增免费、免登录的 HTML 网页分享，取代需要密钥的图片上传。旧版图片外链文档仍可转存。1.0.11 用户可增量更新，完成后自动重启。

1.0.11 支持单文件内嵌截图、可选的 ImgBB 在线分享及本地转存。1.0.10 用户可增量更新，完成后自动重启。

1.0.10 增加截图粘贴、图片附件保存、另存时复制图片及相应撤销/重做支持。1.0.9 用户可通过增量更新获取，完成后自动重启。

1.0.9 增加常规首选关联及实际生效检查、软件内按默认状态显示的设置按钮。1.0.8 可通过增量更新下载改动，完成后自动重启；更新本身不更改默认程序，由用户点击按钮确认。

1.0.8 增加按需组件、小型在线安装器、分块续传与重试，以及安装后的默认打开方式设置引导。1.0.7 及更早部署首次迁移需要运行小安装器；后续相同布局继续支持增量更新。1.0.4 及以上默认更新源用户可在启动时看到更新提示，1.0.2/1.0.3 仍需手动检查。

1.0.7 增加导出动态进度和当前阶段提示；完成后显示文件路径，可打开文件夹；失败时明确提示，避免误报完成。

1.0.6 将 A4 纵向／横向选择移到点击“导出 PDF”后出现的选项窗口；确认后再选择保存位置。

1.0.5 增加文件替换自动重试：临时占用解除后继续更新，无需再次点击；持续失败时安全回滚。重试过程不弹窗，成功后自动重启，最终失败才提示。

1.0.4 起在启动后后台检查更新：只在有新版时显示提示条，无网络或没有新版时不打扰阅读。1.0.2/1.0.3 首次需在“更新 → 检查更新”中再点击“检查更新”，或下载完整安装包升级到 1.0.4；之后才能获得启动通知和增量更新。日常修改保持当前版本号，只有用户明确要求发布时才递增并上传。

有匹配的增量包时，点击“下载并重启更新”，只下载变更文件并在保存确认后自动重启墨阅，重新打开当前文件。兼容小包支持跳过中间版本；运行库或 Word 转换组件改变、安装目录缺少更新状态时使用完整更新。更新失败会恢复旧程序，更新中断后下次启动会先恢复。文档、设置和修改过的示例保留。

升级后的启动阶段会清理已安装版本的完整包、增量包和更新辅助文件；待安装的新版本、设置及额外文件会保留，正在使用的文件留待下次清理。

使用“更新 → 检查更新”，默认从本仓库的最新 Release 检查版本、下载校验并执行更新。也可保存自定义 HTTPS 更新清单地址；既有设置会保留。校验失败、无效清单和版本降级均会被阻止。更新前提示保存文档，覆盖安装保留个人文档和设置。

官方更新清单：`https://github.com/wujianqin0000/inkstone-markdown/releases/latest/download/update.json`。1.0.1 及更早的本地版本可手动填入该地址，或直接运行新版安装包升级。

设置和浏览器缓存位于 `%LOCALAPPDATA%\Inkstone\Data`，与程序安装目录分开。卸载保留该数据目录、额外的个人文件，以及改过的示例文档。

发布新版的步骤和清单格式见 [更新发布说明](docs/更新发布说明.md)。

## 从源码构建

下载官网为 `docs/index.html`、`docs/site.css`、`docs/site.js` 和 `docs/site-assets`，通过 GitHub Pages 从 `main` 分支的 `/docs` 发布，无前端构建依赖。页面会读取 GitHub 最新正式版本的安装包信息；接口不可用时保留最新 Release 页面入口。维护方式见 [官网发布说明](docs/官网发布说明.md)。官网修改不递增应用版本号，也不创建软件 Release。

开发环境需要 Windows x64、.NET SDK 10.0.301、Node.js 24 和 PowerShell 7。终端用户不需要这些开发工具，也不需要安装 Pandoc、Node.js 或 Microsoft Word。

为兼容尚未安装 CET 补丁的原版 Windows 10，应用采用微软提供的 [`CETCompat=false` 构建选项](https://learn.microsoft.com/en-us/dotnet/core/compatibility/interop/9.0/cet-support)。此选项让墨阅的 .NET AppHost 不启用 CET 硬件影子栈保护，适用于完整离线部署的旧系统；Windows 系统防护策略和安装包内完整 .NET 运行库均未改动。具体补测系统及结果见验收记录。

```powershell
pwsh -File scripts/build.ps1 -Version 1.0.7
```

脚本根据 `package-lock.json` 安装前端依赖，准备固定版本 Pandoc、NuGet 依赖、便携 7-Zip/LLVM 构建工具和微软 WebView2 离线运行环境，再构建应用与完整离线安装程序。开发 SDK 需包含固定的 .NET 10.0.9 桌面运行库，以制作完整备用包。Pandoc、7-Zip 和 LLVM 校验值、WebView2 数字签名在构建时检查。`dist/build-receipt.json` 记录安装包的 SHA-256。联网发生在开发机准备依赖时，用户安装时不需要联网。

已准备好依赖时，可以只运行 `scripts/package.ps1`。安装程序和卸载程序由 Windows 自带的 .NET Framework 编译器构建，采用当前用户安装，不强行修改 Windows 的默认文件打开设置。

## 验证

服务层验证使用本地 HTTP 测试服务器，不依赖在线更新站点，也不会执行测试下载包。附加 `--https` 可增加一次真实 HTTPS 通信检查。

```powershell
node scripts/dotnet.mjs restore tests/Inkstone.Checks/Inkstone.Checks.csproj --configfile NuGet.Config --source tools/nuget -r win-x64
node scripts/dotnet.mjs run --project tests/Inkstone.Checks/Inkstone.Checks.csproj --no-restore -r win-x64 -c Release -- artifacts/service-checks
```

应用集成验证使用 `scripts/verify-app.mjs`；安装升级验证使用 `scripts/verify-installer.mjs`。安装升级验证只写入项目的隔离目录，并通过 `--no-register` 禁用系统文件关联与快捷方式。`--verify` 是验收入口，完成后自动退出，正常使用不需要这些参数。

`pwsh -File scripts/verify-offline-package.ps1` 核对完整离线运行环境、内嵌解压器、压缩负载及安装包校验值。`scripts/verify-runtime-sharing.mjs` 验证共享、离线恢复、旧部署迁移和卸载；`scripts/verify-runtime-ui.mjs` 验证错误运行库、损坏备用包、只读元数据和实际窗口功能。

`scripts/verify-pandoc-equivalence.mjs` 对比原版与去符号组件的能力、Markdown AST、转换诊断；`scripts/compare-export-equivalence.py` 对照 HTML、Word 包内容及 PDF 页面像素。Word 仅忽略创建/修改时间和临时导出目录前缀，文档内容、样式、公式与媒体均比较。完整证据见 [验收记录](docs/验收记录.md)。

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

第三方组件及许可见 `THIRD-PARTY-NOTICES.txt` 和安装目录 `Web/third-party-licenses.txt`。Pandoc 为独立可执行文件，随附版权声明、去符号复现说明及对应源代码链接。

增量更新验收：`node scripts/verify-incremental.mjs` 在项目内临时安装目录验证实际替换、自动重启、共享/私人运行库、篡改包拒绝、失败回滚和模拟中断恢复，不修改用户安装。`pwsh -File scripts/verify-editor.ps1` 验证大文档与窗口/导出行为。
