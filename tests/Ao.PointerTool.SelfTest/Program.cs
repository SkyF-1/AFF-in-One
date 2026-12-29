using AFFinOne.AoBridge;
using Arcade.Compose;
using Arcade.Compose.Command;
using Arcade.Compose.Operation;
using Arcade.Gameplay;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

int failures = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
    if (!ok) failures++;
}
PluginText.Configure("en");
Check("插件英文切分预览和剪贴板", PluginText.Format("SplitPreview", 2, 3) == "Split points: 2 · Objects: 3" &&
    PluginText.Format("Pasted", 100, 2) == "Pasted at 100 ms. Objects: 2");
PluginText.Configure("zh-Hans");
Check("插件可切回简体中文", PluginText.Format("PointerPreview", 500, 2) == "500 ms · 2 个物件");
bool connected = true;
long revision = 1;
string chart = "test";
int targetId = 1;
var events = new List<JObject>();
AdeSelectionManager.Instance.SelectedNotes.Add(new ArcArc { Timing = 0, EndTiming = 1000 });
AoPointerTool.Ensure(() => connected, () => new JObject
{
    ["ChartId"] = chart, ["Revision"] = revision,
    ["Objects"] = new JArray(new JObject { ["Id"] = targetId, ["Kind"] = "arc", ["Timing"] = 0, ["EndTiming"] = 1000 })
}, () => revision, () => chart, (name, data) => { if (name == "pointer.split") events.Add(data); });
AoPointerTool tool = AoPointerTool.Instance;

bool Frame(bool c = false, bool v = false, bool click = false, int timing = 500, bool esc = false)
{
    Time.frameCount++; Time.realtimeSinceStartup += .016f;
    AoShortcuts.Split.wasPressedThisFrame = c && !AoShortcuts.Split.isPressed;
    AoShortcuts.Split.isPressed = c;
    AoShortcuts.Select.wasPressedThisFrame = v;
    Keyboard.current.escapeKey.wasPressedThisFrame = esc;
    Mouse.current.leftButton.wasPressedThisFrame = click;
    MeshCollider.Timing = timing;
    AdeGridManager.Instance.Update();
    return tool.TryExecuteOperation().operationExecuted;
}
void Ack()
{
    var request = events.Last(); tool.Complete((string)request["RequestId"], null);
}

Check("工具注册在普通选择之前", AdeOperationManager.Instance.operations[0] == tool);
Frame(c: true); Frame();
Check("点按 C 自动开启点立得且不产生切分", AdeClickToCreate.Instance.Enable && events.Count == 0);
Check("普通点击由切分工具消费", Frame(click: true));
Check("点按 C 后单击立即提交", events.Count == 1 && (int)events[0]["Timings"][0] == 500);
Frame(click: true);
Check("提交未完成时阻止重复点击", events.Count == 1);
Ack();

Frame(c: true, click: true, timing: 750);
Frame(c: true, click: true, timing: 250);
Frame(c: true, click: true, timing: 750);
Check("按住 C 多次点击期间不会提前提交", events.Count == 1);
Frame();
Check("松开 C 一次提交排序去重后的切点", events.Count == 2 &&
    ((JArray)events[1]["Timings"]).Values<int>().SequenceEqual(new[] { 250, 750 }));
Ack();

Frame(c: true, click: true, timing: 300);
targetId = 2;
Frame(c: true, click: true, timing: 700);
Frame();
Check("记录期间固定首个切点的目标", (int)events.Last()["Snapshot"]["Objects"][0]["Id"] == 1);
Ack();

int before = events.Count;
Frame(c: true, click: true);
Frame(c: true, v: true);
Frame();
Check("V 丢弃待提交切点并返回普通选择", events.Count == before && !Frame(click: true));

Frame(c: true, click: true);
Frame(c: true, esc: true);
Frame();
Check("Esc 取消切点且松键不提交", events.Count == before);
Frame(click: true); Ack();
Check("Esc 保留切分工具", events.Count == before + 1);

before = events.Count;
Frame(c: true, click: true);
Application.isFocused = false; Frame(c: true);
Application.isFocused = true; Frame();
Check("失焦取消切点，恢复焦点后松键不提交", events.Count == before);
Frame(c: true, click: true); revision++; Frame(c: true); Frame();
Check("谱面版本变化取消整批切点", events.Count == before);

Frame(click: true);
string cancelled = (string)events.Last()["RequestId"];
Frame(v: true);
Check("V 使在途请求失效", !tool.IsPending(cancelled));

AoShortcuts.TextFocused = true; Frame(c: true);
AoShortcuts.TextFocused = false; Frame();
Check("文本输入期间 C 不切换工具", !Frame(click: true));
Frame(c: true); Frame();
AdeClickToCreate.Instance.Mode = ClickToCreateMode.Arc; Frame();
Check("切换原生绘制方式退出切分", !Frame(click: true));
Frame(c: true); Frame(); connected = false; Frame(); connected = true; Frame();
Check("断连退出切分且重连不恢复危险工具", !Frame(click: true));

var group = ArcArcManager.Instance.Arcs;
var previous = new ArcArc { Timing=0, EndTiming=500, EndPosition=500, XStart=.75f, XEnd=.5f };
var next = new ArcArc { Timing=500, EndTiming=1000, Position=500, EndPosition=1000, XStart=.5f, XEnd=.25f };
previous.ArcGroup = next.ArcGroup = new List<ArcArc> { previous, next };
group.AddRange(previous.ArcGroup);
var mouse = Mouse.current;
var keyboard = Keyboard.current;
var commands = AdeCommandManager.Instance;
var history = commands.History;
bool Point(float x, float y=300, bool down=false, bool alt=false, bool shift=false, bool ctrl=false,
    bool esc=false, bool d=false, bool v=false)
{
    mouse.position.Value = new Vector2(x,y);
    bool press = down && !mouse.leftButton.isPressed;
    mouse.leftButton.wasReleasedThisFrame = !down && mouse.leftButton.isPressed;
    mouse.leftButton.isPressed = down;
    keyboard.altKey.isPressed = alt;
    keyboard.shiftKey.isPressed = shift;
    keyboard.ctrlKey.isPressed = ctrl;
    AoShortcuts.Endpoint.wasPressedThisFrame = d;
    return Frame(v:v, click:press, esc:esc);
}
bool Original() => previous.XEnd == .5f && next.XStart == .5f && previous.YEnd == 0 && next.YStart == 0;
bool Same(float a, float b) => Math.Abs(a-b) < .00001f;
void RenderFrames(int count)
{
    var render = typeof(AoPointerTool).GetMethod("LateUpdate", System.Reflection.BindingFlags.NonPublic |
        System.Reflection.BindingFlags.Instance);
    for (int i=0; i<count; ++i) render.Invoke(tool, null);
}
AoShortcuts.TextFocused = true; Point(400,d:true);
Check("文本输入期间 D 不切换工具", !(bool)tool.State["EditingEndpoints"]);
AoShortcuts.TextFocused = false;
Point(400,d:true); Point(400); RenderFrames(1);
Check("D 进入端点模式，不依赖预选对象", (bool)tool.State["EditingEndpoints"] && !(bool)tool.State["Splitting"]);
Check("端点工具隐藏会误导时间位置的轨道准线", !AdeCursorManager.Instance.VisibleWhenIdle);
var tailLayer = RawImage.Layers["Tail"];
var headLayer = RawImage.Layers["Head"];
var bloom = RawImage.Layers["Bloom"];
float full = tailLayer.rectTransform.sizeDelta.x;
float Gap() => (tailLayer.rectTransform.anchoredPosition - headLayer.rectTransform.anchoredPosition).magnitude;
Check("合拢绘制完整单芯和连续光晕，所有图层均不拦截指针", tailLayer.enabled && !headLayer.enabled && bloom.enabled &&
    RawImage.Layers.Values.All(layer=>!layer.raycastTarget) &&
    Enumerable.Range(43,10).All(i=>tailLayer.texture.Pixels[48*96+i].a>.99f));
Point(400,alt:true); RenderFrames(1);
Check("Alt 首帧缓动，未瞬间展开", Gap() > 0 && Gap() < full*.1f);
RenderFrames(32);
Check("两个完整亮芯共用底光，间距为原宽一半", headLayer.enabled && tailLayer.texture == headLayer.texture &&
    bloom.enabled && Math.Abs(Gap()-full*.5f)<.001f && Original());
Point(394,alt:true); RenderFrames(25);
Check("悬停仅放大前段尾，间距不变", tailLayer.rectTransform.sizeDelta.x > headLayer.rectTransform.sizeDelta.x &&
    Math.Abs(Gap()-full*.5f)<.001f);
Point(406,alt:true); RenderFrames(25);
Check("换侧悬停仅放大后段头", tailLayer.rectTransform.sizeDelta.x < headLayer.rectTransform.sizeDelta.x);
Point(400); RenderFrames(35);
Check("松开 Alt 自动合拢，无谱面变化", !headLayer.enabled && Same(full,tailLayer.rectTransform.sizeDelta.x) && Original());

Check("工具消费空白处点击，避免误选或创建", Point(80,down:true) && !tool.DraggingEndpoint);
Point(80);
Point(200,down:true); Point(217,down:true); Point(217);
Check("独立弧头在命中边缘也能起拖，保留抓取偏移", Same(previous.XStart,.73f) && Original() && history.Count==1);
history.Pop().Undo();
Point(400,down:true); Point(400);
Check("点击不移动没有撤销记录", history.Count==0 && commands.Pending==null);
Point(400,down:true); Point(445,330,down:true); Point(450,345,down:true);
Check("普通拖动两段实时联动且时间不变", previous.XEnd==next.XStart && Same(previous.YEnd,.1f) &&
    previous.YEnd==next.YStart && previous.EndTiming==500 && next.Timing==500 && history.Count==0);
Point(450,345);
Check("公共端点仅提交一个批命令", history.Count==1 && history.Peek() is BatchCommand && commands.Pending==null);
var paired = history.Pop(); paired.Undo();
Check("一次撤销恢复两端", Original());
paired.Do();
Check("重做使用最后一次拖动的位置", Same(previous.YEnd,.1f) && Same(next.YStart,.1f));
paired.Undo();

foreach (int sign in new[] {-1,1})
{
    Point(400+sign*6,down:true,alt:true);
    Point(400+sign*11,down:true);
    float expected = ArcAlgorithm.WorldXToArc(sign*.05f);
    Check("Alt 锁定单端，忽略微光偏移和原连接 " + sign,
        sign<0 ? Same(previous.XEnd,expected) && next.XStart==.5f : Same(next.XStart,expected) && previous.XEnd==.5f);
    Point(400+sign*44,down:true); Point(400+sign*44);
    Check("单端使用 A+ 原生命令 " + sign, history.Count==1 && history.Peek() is EditArcEventCommand);
    history.Pop().Undo();
}
Point(394,down:true,alt:true); Point(340,down:true); Point(390,down:true);
Check("离开后允许重新吸附到原公共端点", Original());
Point(390);
Check("拖回原点不提交", history.Count==0);

var target = new ArcArc { Timing=250,EndTiming=1250,XStart=.4f,XEnd=.2f,YStart=.1f,YEnd=.5f,CurveType=1 };
var hidden = new ArcArc { Timing=500,EndTiming=900,XStart=.36f,YStart=.2f,Hidden=true };
var future = new ArcArc { Timing=501,EndTiming=900,XStart=.36f,YStart=.2f };
var otherPlane = new ArcArc { Timing=500,EndTiming=900,XStart=.36f,YStart=.2f,TimingGroup=2f };
group.AddRange(new[] { hidden, future, otherPlane, target });
float sampledX = ArcAlgorithm.X(.4f,.2f,.25f,1);
var grid = AdeGridManager.Instance;
grid.EnableBeatline = true;
grid.VerticalPanel.localPosition = new Vector3(0,0,7);
bool GridRestored() => !grid.LinesVisible && !grid.EnableVertical && grid.EnableBeatline &&
    !AdeCursorManager.Instance.WallPanelEnabled && grid.VerticalPanel.localPosition.z==7;
Point(400,shift:true);
Check("悬停时按 Shift 不显示网格", GridRestored());
Point(400,down:true,shift:true);
Check("先按 Shift 再起拖，第一帧显示端点所在平面的网格", grid.LinesVisible &&
    Same(grid.VerticalPanel.localPosition.z,-.5f) && Original() && commands.Pending==null);
Point(400,shift:true);
Check("Shift 单击不移动也不留网格或撤销记录", GridRestored() && Original() && history.Count==0);
Point(400,down:true); Point(519,390,down:true);
Check("按固定时间调用曲线采样，忽略隐藏、异平面和未覆盖该时刻的弧",
    previous.XEnd==sampledX && next.XStart==sampledX && Same(next.YStart,.2f));
Point(519,390,down:true,shift:true);
Check("Shift 立即用自定义网格替代 Arc 吸附，公共端点一起移动", grid.LinesVisible &&
    previous.XEnd==grid.X && previous.YEnd==grid.Y && next.XStart==grid.X && next.YStart==grid.Y &&
    previous.EndTiming==500 && next.Timing==500);
Check("显示格线不修改 A+ 开关", !grid.EnableVertical && grid.EnableBeatline && !AdeCursorManager.Instance.WallPanelEnabled);
Point(519,390,down:true,shift:true,ctrl:true);
Check("Ctrl 优先于 Shift，立即隐藏网格并自由拖动", GridRestored() && Same(previous.XEnd,.36f) && Same(previous.YEnd,.2f));
Point(519,390,down:true,shift:true);
Check("按住 Shift 松开 Ctrl 恢复网格", grid.LinesVisible && next.XStart==grid.X && next.YStart==grid.Y);
Point(519,390,down:true);
Check("松开 Shift 原地恢复 Arc 精确坐标", GridRestored() && previous.XEnd==sampledX);
Point(519,390,down:true,ctrl:true);
Check("单独按住 Ctrl 禁用全部吸附", GridRestored() && Same(previous.XEnd,.36f));
Point(519,390,down:true);
Check("松开 Ctrl 恢复 Arc 吸附", previous.XEnd==sampledX);
Point(528,390,down:true);
Check("已吸附时越过捕获半径仍稳定", previous.XEnd==sampledX);
Point(535,390,down:true);
Check("超出释放半径恢复自由拖动", previous.XEnd!=sampledX);
Point(535,390,down:true,esc:true); Point(535,390);
Check("Esc 取消且保留工具", Original() && (bool)tool.State["EditingEndpoints"] && history.Count==0 && commands.Pending==null);
group.RemoveRange(2,4);

grid.EnableVertical=true; grid.EnableBeatline=false;
foreach (int sign in new[] {-1,1})
{
    Point(400+sign*6,down:true,alt:true,shift:true);
    Point(500,375,down:true,shift:true);
    Check("Alt + Shift 锁定单端，松开 Alt 保留网格 " + sign, grid.LinesVisible &&
        (sign<0 ? previous.XEnd==grid.X && previous.YEnd==grid.Y && next.XStart==.5f :
                  next.XStart==grid.X && next.YStart==grid.Y && previous.XEnd==.5f));
    grid.VerticalPanel.localPosition = new Vector3(0,0,3);
    Point(520,395,down:true,shift:true);
    Point(520,395,shift:true);
    Check("松开鼠标保留最后格点，恢复原开关与最新面板位置 " + sign, !grid.LinesVisible &&
        grid.EnableVertical && !grid.EnableBeatline && grid.VerticalPanel.localPosition.z==3 &&
        history.Count==1 && (sign<0 ? previous.XEnd : next.XStart)==grid.X);
    history.Pop().Undo();
}
grid.EnableVertical=false; grid.EnableBeatline=true;
grid.VerticalPanel.localPosition = new Vector3(0,0,7);
Point(400,down:true); Point(519,390,down:true,shift:true); Point(519,390,down:true,ctrl:true);
Point(519,390,down:true,shift:true); Point(519,390,shift:true);
Check("一次拖动切换多种吸附方式，联动仅产生一次撤销", GridRestored() && history.Count==1 &&
    history.Peek() is BatchCommand && next.XStart==grid.X && previous.YEnd==grid.Y);
var gridEdit = history.Pop(); gridEdit.Undo();
Check("网格拖动可撤销", Original());
gridEdit.Do();
Check("重做回到最后一个格点", next.XStart==grid.X && previous.YEnd==grid.Y);
gridEdit.Undo();
Point(400,down:true); Point(519,390,down:true,shift:true); Point(519,390,down:true,shift:true,esc:true);
Point(519,390);
Check("Esc 清理网格并恢复联动端点", GridRestored() && Original() && commands.Pending==null && history.Count==0);

foreach (string reason in new[] {"失焦","断连","换谱","版本变化","退出工具","切换绘制方式","移出谱面"})
{
    Point(400,d:true); Point(400,down:true); Point(450,320,down:true,shift:true);
    bool gridShown=grid.LinesVisible;
    switch(reason)
    {
        case "失焦": Application.isFocused=false; break;
        case "断连": connected=false; break;
        case "换谱": chart+="2"; break;
        case "版本变化": revision++; break;
        case "切换绘制方式": AdeClickToCreate.Instance.Mode=ClickToCreateMode.Arc; break;
        case "移出谱面": AdeGameplayContentInputHandler.InputActive=false; break;
    }
    Point(450,320,v:reason=="退出工具");
    Check(reason+"时回滚拖动并清理网格", gridShown && GridRestored() && Original() &&
        !tool.DraggingEndpoint && history.Count==0 && commands.Pending==null);
    Application.isFocused=connected=AdeGameplayContentInputHandler.InputActive=true;
}
Point(400,d:true); Point(400,v:true);
Check("V 返回选择，恢复 A+ 点击", !Point(400,down:true) && !(bool)tool.State["EditingEndpoints"]);
Check("返回普通选择恢复 A+ 原有轨道准线", AdeCursorManager.Instance.VisibleWhenIdle);
AdeCursorManager.Instance.VisibleWhenIdle = false;
Point(400,d:true); Point(400,v:true);
Check("原本关闭的轨道准线保持关闭", !AdeCursorManager.Instance.VisibleWhenIdle);

Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"FAILED: {failures}");
return failures == 0 ? 0 : 1;
