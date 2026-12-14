# 鼠标切分输入回归

直接链接插件生产源码 `AoPointerTool.cs`，用输入帧和 A+ 调度桩验证收集、提交、取消、失焦、版本变化与操作优先级。
这些检查不执行 Unity 原生渲染；光标和标记的实际外观仍需在 A+ 中验收。

```powershell
dotnet run --project tests/Ao.PointerTool.SelfTest -c Release
```

默认从本机 `x64 - patched` 发行包引用 Newtonsoft.Json，与插件编译使用相同的库；其他环境可传入 `-p:GameDir=...`。
