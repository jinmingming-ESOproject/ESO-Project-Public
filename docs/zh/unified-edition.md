# 统一版说明

[English](../en/unified-edition.md) | **简体中文**

## 1. 统一版是什么

统一版（`EsoEdition=Unified`，由 `installer\EsoStudio.Unified.iss` 安装）把原镜像版（A）、可写版（B）、只读版（C）的功能合并到同一个 `Eso.Studio.exe`。用户不必安装三个独立客户端，统一版在同一窗口中打开经典 `.eso` 容器与 ESOX 磁盘（`.eso2` / `.eso3` / `.esox`）。

## 2. 能力概览

| 模块 | 统一版行为 |
| --- | --- |
| 经典 `.eso` 载荷 | ISO、VHD、VHDX 同客户端支持 |
| 密钥角色 | 只读密钥、写入密钥、鼠标轨迹恢复密钥；ESOX 支持 `.esokey` 信封与二维码 |
| ESOX 磁盘 | 新建/打开 ESO2（32 位 LBA）与 ESO3（64 位 LBA）；通过 `EsoXtsDisk` 附加；在 Windows 磁盘管理格式化 |
| 虚拟挂载 | 经典容器使用 WinFsp 只读虚拟目录；ESOX 使用内核磁盘附加 |
| 在线保存 | VHD/VHDX 保存回 `.eso` 并原子替换 |
| 读保护 | L1–L4 级别、白名单、授权队列；后台授权宿主驻留托盘 |
| 驱动管理 | 启动/停止/启动类型/测试签名/内核调试选项，手动安装与修复驱动，常驻自签名风险横幅 |
| 无驱动导出 | 用户态只读解密导出 VHD/VHDX/IMG/QCOW2，并生成 `.meta.json` sidecar |
| 常驻挂载 | ESO2/ESO3 使用每用户 DPAPI 条目与登录任务；经典 `.eso` 下次启动自动重开上次容器 |
| 本地 API | 45800–45811 回环 HTTP API，双请求头校验 |
| 本地化 | 中英文界面与安装器 |
| 文件关联 | `.eso`、`.eso2`、`.eso3`、`.esox`、`.esokey` |

## 3. 内置第三方运行时

统一版把第三方工具放在 `<安装目录>\redist`：

- `qemu-img.exe` 及其 DLL，用于 QCOW2 导出。
- WinFsp MSI（`WinFsp-2.1.25156.msi`）与 `README-WinFsp.md`。

安装器升级与卸载时保留 `redist` 目录，避免静默删除用户已安装的运行时依赖。

## 4. 重启后的行为

- 最近打开的经典容器路径保存在 `data\last-container.txt`；存在时下次启动自动打开该路径（仅恢复未解锁外壳；未登记常驻挂载时不保存密钥）。
- 登记常驻挂载的 ESO2/ESO3 卷在用户登录后由 `Eso.Studio.exe --persist-mount` 重新附加。已有盘符且已挂载的容器只做提示，不再重复弹解锁；已附加但未格式化的卷仍打开 ESOX 窗口。
- 尚未实现登录前或锁屏阶段的卷恢复。

## 5. 与专用版脚本的关系

`installer` 目录保留旧版 `EsoStudio.Image.iss`、`EsoStudio.Writable.iss`、`EsoStudio.ReadOnly.iss` 脚本，用于从各自输出目录构建 A/B/C 变体。它们共享相同核心代码，但默认功能开关与安装目录不同。新部署应使用统一版。

## 6. 升级与卸载说明

- 升级保留 `data\`（API 密钥、授权白名单、常驻条目、驱动风险确认）与 `redist`。
- 安装器不会自动安装内核驱动；仍需用户手动启用并自行承担风险。
- 卸载不会停止或删除手动安装的 `EsoXtsDisk` 服务；不再需要时请先禁用服务、重启并手动删除。