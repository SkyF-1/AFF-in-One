using AFFinOne.AoBridge;
using Arcade.Compose;
using Arcade.Compose.Operation;
using Arcade.Gameplay.Chart;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

int failures = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
    if (!ok) failures++;
}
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

Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"FAILED: {failures}");
return failures == 0 ? 0 : 1;
