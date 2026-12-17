# WinFsp 运行时（安装包内置）

本目录放置 WinFsp 官方 MSI，供 ESO Studio 安装向导在用户勾选“安装 WinFsp 虚拟目录驱动”时调用。安装后 MSI 与 `qemu-img` 一起保留在 `<安装目录>\redist`，可用于离线重装。

- 版本：WinFsp 2.1.25156
- 官方发布页：https://github.com/winfsp/winfsp/releases/tag/v2.1
- 官方下载地址：https://github.com/winfsp/winfsp/releases/download/v2.1/winfsp-2.1.25156.msi
- 许可证：WinFsp 采用 GPLv3 + FLOSS exception；详情见安装包与官方仓库的 LICENSE 文件。

ESO Studio 不修改 MSI，只按原样调用 `msiexec /i ... /qn /norestart`。若不需要虚拟目录功能，可在安装向导中取消该任务；此时 MSI 仍保留在 `redist`，ESO Studio 仍可正常浏览与编辑容器，只是“打开虚拟目录”按钮不可用。需要时可直接运行 `<安装目录>\redist\WinFsp-2.1.25156.msi` 补装。
