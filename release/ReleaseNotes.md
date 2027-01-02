**Windows 10 / 11 x64**　请在下方 **Assets** 下载 `{{ZIP}}`，完整解压后双击 `AFF in One.exe`。包内自带 .NET 10 运行时、桥接补丁和「折光」皮肤。

在 Arcade-plus 里选中音弧，用 AO 拖动端点、批量平移或等分，在 A+ 里撤销和保存。还可以对照谱面导览检查物量和双指手序，或离线整理谱面库、编辑 SLST 和打包单曲。

![AO 连接 Arcade-plus 后的编辑窗口](https://raw.githubusercontent.com/SkyF-1/AFF-in-One/v{{VERSION}}/docs/images/workspace.png)

### 连接 Arcade-plus 0.6.11

1. 退出 A+ 并备份目录。初次使用请先按[安装指南](https://github.com/SkyF-1/AFF-in-One/blob/v{{VERSION}}/docs/guide/install.md)装好 **BepInEx 5 win_x86**。这一版 A+ 是 32 位程序。
2. 将包内 `Arcade-plus 补丁` 中的 `AFFinOne.Bridge.BepInEx5.dll` 复制到 A+ 的 `BepInEx\plugins`。**升级时请同步替换旧 DLL**，本版使用桥接补丁 {{BRIDGE_VERSION}}（`{{PROTOCOL}}`）。
3. 重启 A+ 并打开谱面，在 AO 按 `F5` 连接。

**已知问题**　部分环境下 A+ 在退出时可能出现 Unity 崩溃提示。建议退出前先在 A+ 按 `Ctrl+S` 手动保存。[查看排查方法](https://github.com/SkyF-1/AFF-in-One/blob/v{{VERSION}}/docs/reference/faq.md#退出-a-时出现-unity-崩溃弹窗)

[从移动一条音弧开始](https://github.com/SkyF-1/AFF-in-One/blob/v{{VERSION}}/docs/guide/first-edit.md) · [谱师使用手册](https://github.com/SkyF-1/AFF-in-One/blob/v{{VERSION}}/docs/index.md) · [常见问题](https://github.com/SkyF-1/AFF-in-One/blob/v{{VERSION}}/docs/reference/faq.md)

**ZIP SHA-256**　`{{SHA256}}`
