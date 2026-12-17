# QEMU qemu-img 运行时（安装包内置）

本目录是 ESO Studio 安装包内置的 `qemu-img` 最小运行时，安装后位于：

```text
<安装目录>\redist\qemu-img.exe
```

同目录还会保留 WinFsp 官方 MSI，两个第三方依赖都在 `<安装目录>\redist`，不再要求用户单独安装 QEMU 或配置 `PATH`。

## 版本与来源

- QEMU 版本：11.1.0（`qemu-img version 11.1.0 (v11.1.0-12130-ge470268ff4)`）。
- 官方 Windows 构建页：https://qemu.weilnetz.de/w64/
- 使用的官方安装器：`qemu-w64-setup-20260811.exe`
- 安装器 SHA-512：`5bcf9eed634e8575a37b74f445af41a2fe4106da512d0c30c368301d4c105037fdfab40a5287367a28a957624cddebbc8c07e16c88ab6634f554cdf3d16bf543`
- 本目录只保留 `qemu-img.exe` 及其 PE 依赖的 DLL，不包含 `qemu-system-*` 等不需要的系统模拟器。

## 许可证

- QEMU 主体：GNU GPL v2，见 `QEMU-COPYING.txt`。
- 随附库：LGPL 及其他许可证，见 `QEMU-COPYING.LIB.txt` 与各 DLL 自带声明。
- 源码获取：`QEMU-SOURCE-OFFER.txt` 记录了 QEMU 11.1.0 的官方源码地址与书面提供说明。

ESO Studio 不修改 `qemu-img.exe`，只把它作为外部转换工具调用。若将来不需要 QEMU 转换能力，可直接删除本目录下的 qemu 文件；不影响 ESO 容器的挂载、浏览和 VHD/VHDX 导出。
