# 鼠标切分与端点编辑回归

直接链接插件的鼠标调度、端点工具、坐标网格和微光源码。用输入帧、正交投影与 A+ 命令桩验证切分、联动、Alt 单端拖动、Shift 网格吸附、Ctrl 自由拖动、撤销和中断回滚。
检查微光的像素、分离间距与图层状态。Unity 实际渲染的外观仍需在 A+ 中验收。

```powershell
dotnet run --project tests/Ao.PointerTool.SelfTest -c Release
```

默认从本机 `x64 - patched` 发行包引用 Newtonsoft.Json，与插件编译使用相同的库；其他环境可传入 `-p:GameDir=...`。
