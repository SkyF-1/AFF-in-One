# 维护谱师使用手册

仓库首页介绍 AO 能做什么。[使用手册](../index.md)按谱师要完成的任务组织。安装和日常操作写在手册里，补丁更新记录留在[桥接补丁说明](../../arcade-plus-patch/使用说明.md)，开发约定见[架构文档](../../ARCHITECTURE.md)。

## 改一项功能时

1. 在 `docs/` 搜索对应的菜单名和快捷键。行为有变时，更新相应教程和速查表。只改内部实现时，一般不需要调整手册。
2. 教程用具体任务做标题。先说完成后能看到什么，再写按顺序执行的步骤。涉及两个窗口时明确写 AO 或 A+。有覆盖、移动、丢失未保存内容的风险时，把提示放在确认动作之前。
3. 新文章用普通 Markdown，站内链接写相对路径并保留 `.md`，方便从 GitHub 直接阅读。在 [config.mjs](config.mjs) 的 `sidebar` 增加入口。常用任务也可以加到[手册首页](../index.md)。
4. 功能还在调整时，先写操作步骤和结果。界面稳定后再补截图，使用示例工程，检查画面里的个人路径。只有核心使用场景变化时才需要改仓库首页。

## 本地预览

文档使用 Node.js 和 VitePress，与 AO 的 .NET 构建相互独立。这个版本用 Node.js 24 和 npm 11 验证。Windows 下可以双击 [preview.cmd](../preview.cmd)，首次运行会安装依赖。预览仅监听本机，按 `Ctrl+C` 停止。

在仓库根目录也可以手动运行以下命令。

```powershell
npm --prefix docs ci
npm --prefix docs run dev
```

提交前运行 `npm --prefix docs run build`，检查站内失效链接。确认首页入口、侧边栏、中文搜索和截图放大都能使用。

仓库和手册首页共用[批量编辑截图](../images/workspace.png)，首次编辑教程使用[单条音弧截图](../images/first-edit.png)。拍摄时连接装有桥接补丁的 A+，等导览加载实际轨道和音符贴图，再分别截取 AO 浅色和深色窗口。深色文件名加 `-dark`。更新截图时一并核对选中数量、平移参数和教程中的坐标。

默认构建路径为 `/`。如果部署到 GitHub Pages 项目路径，在构建前设置 `$env:DOCS_BASE = '/AFF-in-One/'`。产物位于 `docs/.vitepress/dist/`。构建和本地预览不会对外发布。

## 写法参考

- [Microsoft 写作指南](https://learn.microsoft.com/en-us/style-guide/procedures-instructions/writing-step-by-step-instructions)建议用操作目标作标题，写清操作位置和最后一个确认动作。
- [VS Code 入门](https://code.visualstudio.com/docs/getstarted/getting-started)和 [Godot 首个项目](https://docs.godotengine.org/zh-cn/stable/getting_started/first_2d_game/index.html)用一个能检查结果的小任务带读者熟悉工具。
- [Vue 快速上手](https://cn.vuejs.org/guide/quick-start.html)把不同准备条件的读者分开引导。AO 的入门页也给离线使用者保留直接入口。
