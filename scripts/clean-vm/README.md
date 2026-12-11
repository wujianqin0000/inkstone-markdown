# 全新系统离线验收

这些脚本仅用于一次性 Windows 测试虚拟机，不用于用户正在使用的系统。`guest-*.ps1` 检查计算机名、账号、虚拟硬件及随机介质标识，不满足条件即拒绝运行。完整验收还要求普通用户的实际交互桌面会话，拒绝会话 0。

## 已完成的验证

2026-12-11 用户手动重启后，Hyper-V 干净系统补测通过。系统为微软原版 Windows 10 Enterprise LTSC 2021 Evaluation 中文 x64（10.0.19044）；镜像 SHA-256 为 `2181eaaeed2f1a78be41f45692671db050d9ff76291f767ab696147c8a322da3`。零网卡、无宿主共享目录，安装前原生 API、注册表和物理文件均确认没有 WebView2，也没有共享 .NET 桌面运行库。

普通账号 InkstoneTest 在实际桌面会话 1 完成完整离线安装、HTML/PDF/Word 导出、14 项窗口检查和离线重装。来宾 29 项检查及独立输出检查全部通过；PDF 纵向 4 页、横向 5 页及 Word 渲染的 4 页均逐页查看。原版 Windows 10 的 CET AppHost 启动问题已修复，并从干净基线重新验证。旧 QEMU 登录失败、会话 0 安装失败和修复前 CET 失败证据均保留，不计为通过。

首次补测的 1.0.3 证据已归档到 `evidence-test-v1.0.3-final`。用户明确授权发布后，最终 1.0.4 完整包又从相同干净基线重新完成全部 29 项检查与 14 项窗口检查，宿主与来宾导出对比保持一致，Word 再次逐页查看。没有覆盖用户正在使用的程序。结果与边界见 `docs/验收记录.md`；原始证据、完整磁盘和一次性测试账号凭据位于忽略提交的 `artifacts/clean-vm`，不得提交密码、自动应答文件或磁盘镜像。

## Hyper-V 接续流程

宿主 Hyper-V 的启用得到用户明确授权，采用 `-NoRestart` 后由用户自行重启。测试机名 `Inkstone-Offline-QA`、ID `be313361-8cdb-4c01-9655-e2caaf45f704`。只使用项目内 `windows-hyperv.vhdx` 与 `qa-hyperv.vhdx`，零网卡、不创建交换机、禁用自动启动和自动检查点。当前测试已完成，来宾保持关机。

1. `invoke-hyperv-action.ps1 -Action Status -Wait` 通过管理员辅助进程查询实际状态。`hyperv-action.ps1` 在变更前核对虚拟机身份、项目磁盘归属和零网卡。原 QEMU VHDX 的 NTFS SparseFile 标志需在关机时清除；`Start` 仅对这两块自有测试盘处理。
2. 干净操作系统与测试盘副本保存在 `clean-hyperv-baseline`，复制收据记录了校验值。只允许在确认来宾关机后恢复活动测试盘；原基线不修改。
3. 如需更换候选包，先关机，再用 `prepare-media.py --refresh --rebuild --update-candidate` 保留随机标识并刷新包及 SHA-256，随后用 `prepare-hyperv-media.py --output-name <新的qa文件名>.vhdx` 创建带 MBR 的测试介质。不得写入正在使用的磁盘。
4. `Start` 启动后，`SyncScripts` 将最新脚本写入带匹配标识的测试盘，并移除本次旧自动测试入口，不配置自动登录。`GuestStatus` 仅在来宾运行时使用。
5. `Screenshot`、`GuestKey` 和 `SelectStandardUser` 通过 Hyper-V 官方虚拟键盘、鼠标和帧缓冲接口进入一次性测试账号。屏幕解码处理 RGB565 数据前的 4 字节前缀；选账号坐标只适用于已核对的 1024×768 登录画面。密码从忽略提交的介质凭据读取，不在输出中显示，不输入宿主账号凭据。
6. `StandardBaseline` 可通过 PowerShell Direct 只采集缺失证据；该会话 0 结果不能证明 GUI 安装正常。完整测试必须在普通账号桌面已打开时使用 `InteractiveTest`，注册 `Interactive/Limited` 的一次性计划任务运行现成 `guest-check.ps1`，不存储任务密码、不提权。脚本核对包 SHA-256、版本、初始空目录、无网络和运行库缺失，然后执行实际安装与导出。
7. 来宾自动正常关机后，刷新 `Status`，运行 `collect-hyperv-results.py baseline|test`。收集器要求 120 秒内的关机、ID、网卡和磁盘证据，转换并只读提取 FAT32 结果；失败时 `--allow-failed` 只用于诊断。
8. `verify-evidence.py` 独立检查 HTML 资源内嵌、两种 PDF 的纸张/页数/末尾文字、Word 原生公式/表格/媒体结构和导出文件 SHA-256。随后用 Poppler 渲染所有 PDF 页面、用文档技能的 `render_docx.py` 与项目内便携 LibreOffice 渲染 Word，并逐页查看，不能只凭脚本退出码判定效果。

`invoke-hyperv-action.ps1 -Wait` 最多等待约 10 秒。超时不等于操作已停止，应先查看对应 `hyperv-<Action>.json` 和日志，再决定后续动作，避免重复启动安装或覆盖测试盘。普通 PowerShell 权限不等于 Windows 管理员令牌；宿主 Hyper-V 操作使用已授权的隐藏管理员辅助进程，来宾软件安装仍为普通用户。

## 工具与历史流程

使用 Codex 捆绑 Python；项目私有 `.cache/vm-python` 提供 pyfatfs 1.1.0、fs 2.4.16、setuptools 80.9.0，不修改系统 Python。QEMU、微软 ISO、便携 LibreOffice 与下载记录保存在项目 `tools` 下，不安装到宿主系统。

原始 QEMU 系统安装、磁盘和诊断日志保留。`run-vm.mjs`、`collect-results.py`、`screenshot.mjs`、`control.mjs` 只属于早期 QEMU 路径，本机反复出现登录停滞，该路径没有完成验收。现在使用现有系统的 Hyper-V 副本，不继续修改自动登录。磁盘转换曾通过逐块比较，不删除原系统。

结果仅覆盖记录中的系统和样例；Microsoft Word 本体尚未逐页检查，复杂公式、极宽表格和特殊 Mermaid 仍须按实际文档复核。
