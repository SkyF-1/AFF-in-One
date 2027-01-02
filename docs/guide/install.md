# 安装 AO 并连接 Arcade-plus

要在 A+ 里编辑音弧、查看手序或同步时间轴，需要给 A+ 安装桥接补丁。只想[整理已有谱面](../library/organize.md)或[打包单曲](../library/export.md)，启动 AO 后就能离线操作。

## 启动 AO

适用环境为 Windows 10 或 11 x64，配合 Arcade-plus 0.6.11。根据手头的文件选择一种方式。

| 你拿到的文件 | 怎么启动 |
| --- | --- |
| [Windows 免安装包](https://github.com/SkyF-1/AFF-in-One/releases)（推荐） | 在 **Assets** 中下载以 `-win-x64.zip` 结尾的文件。完整解压后，打开 `AFF in One` 文件夹，双击 `AFF in One.exe`。包内自带 .NET 10 运行时。 |
| [项目源码](https://github.com/SkyF-1/AFF-in-One) | 在仓库页选择 **Code → Download ZIP**，解压到本地。安装 [.NET 10 SDK x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)，双击根目录的 `AO.cmd`。首次构建需要联网下载依赖。 |

打开后左上角显示连接状态。还没装补丁时，可以先让 AO 保持打开。想使用截图中的外观，在 **文件 → 首选项 → 常规 → 界面皮肤** 选择免安装包自带的「折光」，点 **应用**。

## 给 A+ 安装桥接补丁

先退出 A+，备份整个 Arcade-plus 文件夹。如果已经装好 BepInEx 5，可以直接从第 3 步开始。

1. 下载 [BepInEx 5.4.23.6 的 win_x86 包](https://github.com/BepInEx/BepInEx/releases/download/v5.4.23.6/BepInEx_win_x86_5.4.23.6.zip)，解压到 `Arcade-plus.exe` 所在目录。**即使发行包目录写着 x64，这一版 A+ 进程仍是 32 位，插件加载器要选 win_x86。**
2. 启动一次 A+ 再退出。确认目录中出现了 `BepInEx\plugins`。
3. 打开 AO 程序旁的 `Arcade-plus 补丁` 文件夹，使用源码时打开 `arcade-plus-patch\dist`。将其中的 `AFFinOne.Bridge.BepInEx5.dll` 复制到 A+ 的 `BepInEx\plugins`。更新时覆盖旧 DLL，只保留一份。
4. 重新启动 A+，打开一个自制谱工程，切到要编辑的难度。

当前 AO 使用 `ao-bridge-6` 协议，配套补丁为 **2.0.0**。如果 AO 提示协议不匹配，请退出 A+，按第 3 步替换插件并重启。

插件加载成功后，`BepInEx\LogOutput.log` 中会有一行包含 `bridge listening` 和监听地址。

## 检查连接

1. 回到 AO，点 **通信 → 连接** 或按 `F5`。如果左上角已显示「已连接」，直接继续。
2. 核对工具栏中的曲目和难度。在 A+ 选中一条音弧，AO 的「选中物件」里应出现对应的 Arc。

现在就可以[移动一条音弧并撤销](./first-edit.md)。如果没看到已连接，按[连接排查步骤](../reference/faq.md)检查日志和端口。

> 连接只用于本机，默认地址为 `127.0.0.1:40513`。桥接端口没有身份验证，请勿转发到外网。

## 更新 AO

先在 A+ 保存谱面，退出两个程序。把新版解压到新目录，按上面第 3、4 步同步更换桥接补丁，再启动新版 AO。默认配置和谱面库索引在 `%APPDATA%\AFF in One`，新版会继续使用。

使用便携模式时，先[备份设置和谱面库](../reference/workspace.md#备份设置和谱面库)，把旧版的整个 `config` 目录复制到新版目录，继续使用 `portable.marker` 或 `--portable`。确认谱面工程都能打开后再清理旧目录。
