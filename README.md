# <img src="docs/public/ao.png" width="38" alt=""> AFF in One

**AFF in One（AO）是给 Arcade-plus 谱师用的 Windows 桌面工具。** 在 A+ 里选中音弧，用 AO 批量调整端点、位置和节奏。修改直接显示在 A+ 里，可以照常撤销和保存。

**[下载最新版（Windows x64）](https://github.com/SkyF-1/AFF-in-One/releases)**　·　[安装与连接](docs/guide/install.md)　·　[谱师使用手册](docs/index.md)　·　[快捷键速查](docs/reference/shortcuts.md)　·　[常见问题](docs/reference/faq.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/workspace-dark.png">
  <img src="docs/images/workspace.png" alt="AO 连接 Arcade-plus 后的编辑窗口。左侧选中了 16 个物件，中间可平移其中 7 条 Arc，右侧导览显示 A+ 的轨道和音符。">
</picture>

AO 窗口使用[折光皮肤](skins/README.md)，右侧的谱面导览沿用 A+ 当前的轨道、音符和音弧配色。[从移动一条音弧开始 →](docs/guide/first-edit.md)

## 写谱时能做什么

| 想做的事 | 用 AO 怎么做 |
| --- | --- |
| 让两段弧接得更自然 | 在 A+ 按 `D` [拖动接点](docs/editing/endpoints.md)，按住 `Shift` 对齐网格，也可以只拖一端。 |
| 一次调整整段音弧 | [框选、平移和等分](docs/editing/batch.md)，或让短弧在[两条基准弧之间折返](docs/editing/snap.md)。 |
| 复用上一段副歌 | 用[谱面导览](docs/analysis/overview.md)对照两段，再[只复制其中的地键](docs/editing/selection.md)。 |
| 检查谱面 | 在 A+ 预览[左右手分配](docs/analysis/hands.md)，对照[物量与峰值密度](docs/analysis/statistics.md)。 |
| 整理和分享作品 | [保留原目录收录谱面](docs/library/organize.md)，设置试听、[打包单曲](docs/library/export.md)或[批量导出到壳子](docs/library/shell.md)。 |

## 开始使用

- **运行 AO**　在 Windows 10 / 11 x64 上，下载文件名以 `-win-x64.zip` 结尾的程序包，完整解压后双击 `AFF in One.exe`。包内自带 .NET 10 运行时。使用源码时，安装 .NET 10 SDK 后双击 [AO.cmd](AO.cmd)。
- **连接 A+**　适配 Arcade-plus 0.6.11。按[安装指南](docs/guide/install.md)装好 **BepInEx 5 win_x86** 和包内「Arcade-plus 补丁」中的桥接 DLL，重启 A+，在 AO 按 `F5` 连接。
- **切换语言**　在“文件 → 首选项 → 常规 → 界面语言”选择“跟随系统”“简体中文”或“English”，点击“应用”即可切换。默认跟随系统，中文系统显示简体中文，其他系统显示英语。
- **English UI**　Go to **File → Preferences → General → Language**, select **English**, then click **Apply**. The bundled bridge plugin follows AO’s language when connected.
- **离线使用**　不启动 A+ 也可以整理谱面库和打包。导出读取磁盘上的文件，改谱后记得先在 **A+ 按 `Ctrl+S`**。

## 项目资料

[架构与开发约定](ARCHITECTURE.md) · [桥接补丁说明](arcade-plus-patch/使用说明.md) · [手序分析原理](src/Ao.Core/Analysis/Fingering/README.md) · [发布指南](release/README.md) · [文档维护](docs/.vitepress/README.md) · [MIT 许可](LICENSE)

AO 是独立社区项目，与 Arcade-plus 官方无隶属关系。仓库不含 Arcade-plus 本体或 BepInEx 运行包。项目文档由 AI 生成。
