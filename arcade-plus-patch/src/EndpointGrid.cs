using System;
using System.Reflection;
using Arcade.Compose;
using Arcade.Gameplay;
using UnityEngine;

namespace AFFinOne.AoBridge
{
    /// <summary>在端点所在的时间平面借用 A+ 的坐标网格，不切换节拍线或修改用户网格配置。</summary>
    internal sealed class EndpointGrid
    {
        // A+ 0.6.11 的 AttachVerticalX/Y 在没有绘制格线时直接返回输入值。
        // 用原生刷新方法填充同一组格线。两个非公开入口只在此处绑定一次。
        private static readonly Action<AdeGridManager> Refresh = (Action<AdeGridManager>)
            typeof(AdeGridManager).GetMethod("UpdateVertical", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.CreateDelegate(typeof(Action<AdeGridManager>));
        private static readonly Action<AdeCursorManager, bool> SetWall = (Action<AdeCursorManager, bool>)
            typeof(AdeCursorManager).GetProperty(nameof(AdeCursorManager.WallPanelEnabled))
                ?.GetSetMethod(true)?.CreateDelegate(typeof(Action<AdeCursorManager, bool>));

        private AdeGridManager owner;
        private Vector3 originalPosition, drawnPosition;

        internal void Show(float z)
        {
            AdeGridManager grid = AdeGridManager.Instance;
            AdeCursorManager cursor = AdeCursorManager.Instance;
            if (grid == null || grid.VerticalPanel == null || cursor == null || Refresh == null || SetWall == null)
                throw new InvalidOperationException(PluginText.Get("GridUnavailable"));

            // A+ 每帧先按轨道光标更新面板。保留它最近一次给出的位置，松键时归还。
            Vector3 position = grid.VerticalPanel.localPosition;
            if (owner != grid || !position.Equals(drawnPosition)) originalPosition = position;
            owner = grid;
            drawnPosition = new Vector3(position.x, position.y, z);
            grid.VerticalPanel.localPosition = drawnPosition;

            bool vertical = grid.EnableVertical;
            bool wall = cursor.WallPanelEnabled;
            try
            {
                grid.EnableVertical = true;
                SetWall(cursor, true);
                Refresh(grid);
            }
            finally
            {
                // 只保留格线，其他输入操作看到的仍是 A+ 的原始开关。
                grid.EnableVertical = vertical;
                SetWall(cursor, wall);
            }
        }

        internal Vector2 Attach(Vector2 point) =>
            new Vector2(owner.AttachVerticalX(point.x), owner.AttachVerticalY(point.y));

        internal void Hide()
        {
            AdeGridManager grid = owner;
            owner = null;
            if (grid == null || grid.VerticalPanel == null) return;
            if (grid.VerticalPanel.localPosition.Equals(drawnPosition))
                grid.VerticalPanel.localPosition = originalPosition;
            if (grid == AdeGridManager.Instance && AdeCursorManager.Instance != null &&
                ArcTimingManager.Instance != null && ArcCameraManager.Instance != null)
                Refresh(grid);
        }
    }
}
