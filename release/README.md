# 发布 Windows x64 免安装包

在仓库根目录用 64 位 PowerShell 7.3 或更高版本运行 [release.ps1](../release.ps1)。脚本只在本机打包和验证，保留已有发行包，不会修改 Git 标签或向 GitHub 上传文件。

## 准备环境

- 安装 [.NET 10 SDK x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)，首次还原依赖需连接 NuGet。桌面程序使用 .NET 10，A+ 插件仍以 .NET Framework 4.7.2 为目标。
- 准备一份 [已安装 BepInEx 5 win_x86 的 Arcade-plus 0.6.11](../docs/guide/install.md)。使用普通 Windows 桌面会话，手序预览测试需要可用的图形设备。
- 将 `AO_GAME_DIR` 设为包含 `Arcade-plus.exe` 的目录，也可用 `-GameDir` 指定。未设置时沿用 [鼠标工具自检](../tests/Ao.PointerTool.SelfTest/Ao.PointerTool.SelfTest.csproj) 的本机默认路径。

## 生成候选包

```powershell
$env:AO_GAME_DIR = 'D:\Arcade-plus'
pwsh -NoProfile -File ./release.ps1 -Version 0.1.0
```

使用三段式版本号，可带前缀 `v`。已有同名输出目录时，改用新目录复测，例如追加 `-OutputDirectory ./publish/v0.1.0-check2`。

| 输出到 `publish/v0.1.0/` | 用途 |
| --- | --- |
| `AFF-in-One-v0.1.0-win-x64.zip` | 上传到 GitHub Release 的程序包 |
| `AFF-in-One-v0.1.0-win-x64.zip.sha256` | 本地留存的 SHA-256 校验值，正文也会显示 |
| `ReleaseNotes.md` | 复制到 GitHub 的发布正文 |

每次构建使用全新的临时目录。脚本先执行语言边界、核心、通信、鼠标工具和窗口自检，再从当前源码构建桌面程序和桥接插件，核对编译后的协议与插件版本，打包折光皮肤和许可文件。仓库的 `dist` 和本机 A+ 安装目录不会被覆盖。

脚本解压新 ZIP，用独立配置启动 AO，确认加载包内运行时并正常退出。随后用解压的皮肤和插件测试皮肤切换、谱面查询、编辑、撤销、保存与手序预览。Unity 测试使用临时 A+ 副本和合成谱面。自检失败时按照输出定位失败步骤，参考[回归验证](../ARCHITECTURE.md#回归验证)单独复测。若出现 Mono 退出清理警告，请核对保存和备份检查结果，详见[常见问题](../docs/reference/faq.md)。

## 创建 GitHub Release

1. 定稿前更新 [ReleaseNotes.md](ReleaseNotes.md) 和 [使用说明.txt](使用说明.txt)。保留模板中的双花括号，版本、协议、包名和校验值由脚本填入。升级依赖时核对 [第三方许可](Write-Notices.ps1) 和 [补充文本](licenses/)。
2. 将本次发布改动提交到目标分支，确认工作区干净，从该提交重新打包。检查 `git rev-parse HEAD`，推送后让标签指向同一提交。
3. 用测试工程完成一次人工联动。按 [安装指南](../docs/guide/install.md) 替换插件，按 `F5` 连接，在 A+ 拖动弧端点并撤销，取消一次鼠标切分，再确认保存和重新打开后的谱面符合预期。
4. 进入 [New release](https://github.com/SkyF-1/AFF-in-One/releases/new)，创建与包名一致的标签，如 `v0.1.0`。首版标题建议用 **AFF in One v0.1.0 — 首个公开发行版**。粘贴输出目录的 `ReleaseNotes.md`，附上 ZIP，保存草稿。
5. 核对附件名和 SHA-256。说明中的截图、手册链接都指向对应版本标签，标签公开后生效。正式版选中 **Set as the latest release** 并发布，再从 README 下载入口验证附件。
