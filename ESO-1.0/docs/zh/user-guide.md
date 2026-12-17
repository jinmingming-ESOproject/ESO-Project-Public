# 用户使用说明

[English](../en/user-guide.md) | **简体中文**

## 1. 构建与启动

ESO 1.0 是面向 Windows 10/11 x64 的源码版本，使用 .NET SDK 9 构建：

```powershell
dotnet build src\Eso.Studio\Eso.Studio.csproj -c Release -p:Platform=x64
dotnet build src\Eso.Cli\Eso.Cli.csproj -c Release
```

运行 `Eso.Studio.exe` 打开图形客户端，或使用构建得到的 `eso` 命令行执行脚本化操作。容器宿主模板由 `src\Eso.Host\Eso.Host.csproj` 构建。

## 2. 新建或打开容器

1. 点击“新建容器”。
2. 选择载荷类型：
   - **VHD / VHDX**：动态虚拟磁盘，设置容量后创建。
   - **ISO**：选择源文件夹，可勾选 COW 写入层与低内存流式 ISO 模式。
3. 设置只读密钥与写入密钥（两者必须不同）。恢复密钥为可选项，可用鼠标轨迹生成，只能只读打开。
4. 准备 `Eso.Host.exe` 宿主模板。命令行创建时若模板不在同目录，传入 `--stub <Eso.Host.exe>`。
5. 创建完成后客户端会打开容器。VHD/VHDX 需要时可在 Windows 磁盘管理中初始化、格式化后刷新。

## 3. 密钥与权限

| 密钥 | 能力 |
| --- | --- |
| 只读密钥 | 列出、预览、导出文件；写操作会被拒绝 |
| 写入密钥 | 导入、新建、重命名、删除并保存回 `.eso` |
| 恢复密钥 | 遗失读写密钥时的只读恢复入口 |

所有密钥解包同一个数据加密密钥；角色隔离由宿主与 Studio 的软件层执行。恢复密钥文件应与容器分开存放。

## 4. 主窗口

- 左侧为目录树，右侧为内容预览与编辑区。
- 根据客户端预览处理器支持 Markdown、文本、CSV、图片、音视频与 HTML 预览。
- 导入/导出、重命名、删除和“保存到 ESO”需要写入密钥。
- 保存时会重打包卷并原子替换原 `.eso`；运行的宿主来自复制的宿主前缀，因此替换原文件是安全的。

## 5. 虚拟目录（WinFsp）

- 可将只读虚拟目录挂载到 `<容器>.eso.files`，不占用盘符。
- 读取经由 `EsoRandomAccessVolume` 按需 AES-GCM 解密，使用有上限的块缓存，不会生成完整明文镜像。
- 对虚拟目录的写操作会返回写保护错误；修改请使用 Studio 并保存回 `.eso`。
- 该功能需要安装 WinFsp 2.x。

## 6. 本地 API

Studio 在容器解锁期间于 `127.0.0.1:45800`（被占用时尝试 `45801–45811`）提供仅回环可访问的本地 HTTP API。请求必须同时携带 `X-ESO-Api-Key`（应用目录下 `data\api-key.txt` 中的安装级密钥）与 `X-ESO-User-Key`（容器密钥）。

接口：`GET /health`、`GET /v1/volume`、`GET /v1/list`、`GET /v1/read`、`PUT /v1/write`、`POST /v1/mkdir`、`POST /v1/delete`、`POST /v1/save`。写接口需要写入角色。

## 7. 命令行接口

```text
eso create  --source <目录> --out <文件.eso> --read-key <密钥> --write-key <密钥>
            [--recovery-key <密钥>] [--stub <Eso.Host.exe>] [--label <卷标>]
            [--iterations <次数>] [--ui <界面.json>] [--write-layer] [--stream-iso]
eso create-image --out <文件.eso> --size-mb <64-2048> --read-key <密钥> --write-key <密钥>
            [--vhdx] [--recovery-key <密钥>] [--stub <Eso.Host.exe>] [--label <卷标>]
            [--ui <界面.json>]
eso info    <文件.eso>
eso verify  <文件.eso> --key <密钥>
eso extract <文件.eso> --key <密钥> --out <目录>
eso decrypt <文件.eso> --key <密钥> --out <文件.iso|文件.vhd|文件.vhdx>
```

`extract` 用于 ISO 载荷；VHD/VHDX 容器请使用 `decrypt` 导出磁盘镜像。

## 8. 已知限制

- 宿主协议单文件读取上限为 8 MB；更大的 Studio 读取使用 `Materialize`。
- ISO 卷上限 1.5 GB，单文件上限 2 GB，单次写入上限 16 MB。
- ISO 未启用写入层时，即使使用写入密钥也保持只读。
- 虚拟目录是只读的。
- 解锁角色由软件层控制；只读与写入密钥解包同一个 DEK。
- 请只打开可信来源的容器，特别是定义了 `mode=host` 界面清单的容器。