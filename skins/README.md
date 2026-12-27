# AO 界面皮肤

[下载折光 1.0.0](dist/Refraction.aoskin) · [浅色预览](Refraction/preview.png) · [深色预览](Refraction/preview-dark.png) · [查看配色和图形](Refraction/skin.json)

AO 默认使用内置外观。皮肤包可以单独发布、安装和更新。构建 AO 时，程序不会把这个目录中的文件复制或嵌入应用。

## 安装与切换

1. 打开「文件 → 首选项… → 常规」，在「界面皮肤」旁点「导入…」，选择 `.aoskin` 文件。无需解压。
2. AO 安装后立即预览。可以在上方切换浅色、深色或跟随系统，检查两套配色。
3. 点「应用」或「确定」保存。要保留皮肤包但停用外观，选「默认」再点「应用」。

取消或关闭首选项会恢复上次保存的选择。安装、确认更新和确认移除会立即改变本地文件。移除正在使用的最后一个副本时，AO 也会清除已保存的皮肤选择。包缺失或损坏时，AO 仍可使用内置外观。

界面皮肤只影响 AO 的窗口、面板和控件。谱面导览与完整谱面继续使用 Arcade-plus 提供的贴图及音弧颜色。

## 存放位置

- 默认安装到 `%APPDATA%\AFF in One\Skins`。便携模式安装到程序目录的 `config\Skins`。指定 `AO_CONFIG_DIR` 时，安装到该目录下的 `Skins`。
- 也可手动把包放在程序旁的 `Skins` 目录。AO 仅读取这个目录，不能通过首选项删除其中的文件。手动放置或替换后，点击皮肤选择框旁的刷新按钮。
- 相同 ID 优先读取用户安装的副本。再次导入同 ID 的包需要确认。将鼠标悬停在皮肤选择框上可查看作者、版本和文件路径。

## 制作皮肤

`.aoskin` 是一个不超过 4 MiB 的 ZIP 文件。根目录只允许 UTF-8 编码的 `skin.json`（最多 1 MiB）和可选的 `preview.png`（最多 2 MiB）。预览图用于发布展示，AO 运行时只读取清单。包里不能添加子目录、链接、其他素材、脚本或 XAML。

下面的清单仅更改焦点颜色，其他配色沿用内置值。

```json
{
  "schemaVersion": 1,
  "id": "my-iris",
  "name": "鸢尾",
  "version": "1.0.0",
  "author": "示例作者",
  "light": { "FocusBrush": "#704880" },
  "dark": { "FocusBrush": "#D7ADDF" }
}
```

- `id` 长度为 1 到 64，允许小写英文字母、数字及中间的连字符和下划线。保留 `default` 与系统设备名。制作另一款皮肤时请用新 ID，更新已有皮肤时保留原 ID。
- `name`、`version`、`author` 均为 1 到 64 个字符的单行文本。字段名区分大小写，不接受重复或未知字段。
- `light` 和 `dark` 都要提供，可填空对象。颜色使用 `#RRGGBB` 或 `#AARRGGBB`。支持的配色键见[折光清单](Refraction/skin.json)。设置 `RibbonBackground` 会启用面板标题斜切色带，建议同时设置 `RibbonForeground` 和 `RibbonAccent`。主按钮的底色、悬停色和文字颜色分别由 `PrimaryBrush`、`PrimaryHover` 和 `PrimaryForeground` 控制。

### 可选装饰

可在清单中添加 `artwork` 对象，按需提供以下位置。浅色和深色共用图形，图层可引用各自的配色键。

| 键 | 位置 | 缩放 |
| --- | --- | --- |
| `title` | 窗口标题栏 | 居中等比铺满 |
| `panel` | 面板标题栏 | 靠右等比铺满 |
| `corner` | 选中物件列表底图 | 右下角等比适配 |
| `action` | 编辑面板操作按钮 | 拉伸填满 |

每个位置的 `width`、`height` 为 1 到 4096 的整数。`layers` 包含 1 到 64 个图层，按顺序绘制。每层需提供路径 `path` 和填充 `fill`，可选填 0 到 1 的 `opacity`。填充可以是颜色或配色键。路径需以 `M` 开始，只支持绝对指令 `M L H V C Q Z`，最多 32768 个字符，坐标绝对值不超过 16384。

```json
{
  "artwork": {
    "panel": {
      "width": 160,
      "height": 34,
      "layers": [
        { "path": "M40 0H78L44 34H6Z", "fill": "FocusBrush", "opacity": 0.12 }
      ]
    }
  }
}
```

### 打包与发布

在项目根目录用 PowerShell 7.3 或更新版本运行以下命令。默认输出到 `skins/dist`。脚本只打包清单和 `preview.png`，AO 导入时会验证完整格式。

```powershell
pwsh -NoProfile -File ./skins/Pack.ps1 -Source ./skins/Refraction
```

分发时可分别提供 AO 程序和 `.aoskin` 文件。折光的装饰由清单中的矢量路径绘制，预览使用模拟谱面数据。发布自制皮肤前，请核对图形、名称和预览图的使用权。独立打包本身不会授予第三方素材的使用许可。
