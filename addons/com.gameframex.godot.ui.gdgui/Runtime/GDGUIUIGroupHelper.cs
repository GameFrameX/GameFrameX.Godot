using GameFrameX.UI.Runtime;
using Godot;

namespace GameFrameX.UI.GDGUI.Runtime
{
    /// <summary>
    /// GDGUI 界面组辅助器。
    /// </summary>
    public partial class GDGUIUIGroupHelper : UIGroupHelperBase
    {
        private int m_Depth;
        private Control m_Container;

        /// <summary>
        /// 获取该界面组的实际 Control 容器节点（用于保持 CanvasItem 锚点与 ZIndex 继承链）。
        /// </summary>
        public Control Container
        {
            get { return m_Container; }
        }

        /// <summary>
        /// 获取界面组深度。
        /// </summary>
        public override int Depth
        {
            get { return m_Depth; }
            protected set { m_Depth = value; }
        }

        /// <summary>
        /// 设置界面组深度（GameFrameX 约定 Depth 越小越靠前，映射到 Godot ZIndex 取反并按升序重排兄弟节点以保证渲染与输入命中一致）。
        /// </summary>
        /// <param name="depth">界面组深度。</param>
        public override void SetDepth(int depth)
        {
            m_Depth = depth;
            if (m_Container != null)
            {
                // 每组预留 10 个 ZIndex 槽位供组内多窗体叠放，且取反对齐 Godot ZIndex 越大越靠前语义。
                m_Container.ZIndex = -depth * 10;
                ReorderSiblingByZIndex(m_Container);
            }
        }

        private static void ReorderSiblingByZIndex(Control target)
        {
            var parent = target.GetParent();
            if (parent == null)
            {
                return;
            }

            var targetIndex = 0;
            var childCount = parent.GetChildCount();
            for (var i = 0; i < childCount; i++)
            {
                var child = parent.GetChild(i);
                if (ReferenceEquals(child, target))
                {
                    continue;
                }

                if (child is CanvasItem canvas && canvas.ZIndex <= target.ZIndex)
                {
                    targetIndex++;
                }
            }

            parent.MoveChild(target, targetIndex);
        }

        /// <summary>
        /// 创建并挂载界面组辅助器。
        /// </summary>
        /// <param name="root">UI 根节点。</param>
        /// <param name="groupName">界面组名称。</param>
        /// <param name="uiGroupHelperTypeName">界面组辅助器类型名。</param>
        /// <param name="customUIGroupHelper">自定义界面组辅助器。</param>
        /// <param name="depth">界面组深度。</param>
        /// <returns>界面组辅助器实例。</returns>
        public override IUIGroupHelper Handler(Node root, string groupName, string uiGroupHelperTypeName, IUIGroupHelper customUIGroupHelper, int depth = 0)
        {
            if (root == null)
            {
                return null;
            }

            // 对齐 Unity UGUIUIGroupHelper：建组时把 UIComponent.DesignResolution 应用到显示层。
            ApplyDesignResolution(FindUIComponent(root)?.DesignResolution);

            var container = new Control
            {
                Name = groupName
            };
            container.MakeFullScreen();
            container.MouseFilter = Control.MouseFilterEnum.Ignore;
            root.AddChild(container);
            m_Container = container;

            Name = "UIGroupHelper";
            container.AddChild(this);
            SetDepth(depth);
            return this;
        }

        /// <summary>
        /// 沿父链查找所属界面组件。
        /// </summary>
        /// <param name="root">UI 根节点。</param>
        /// <returns>所属界面组件，未找到返回 null。</returns>
        private static UIComponent FindUIComponent(Node root)
        {
            var current = root;
            while (current != null)
            {
                if (current is UIComponent component)
                {
                    return component;
                }

                current = current.GetParent();
            }

            return null;
        }

        /// <summary>
        /// 把设计分辨率配置应用到 GDGUI 显示层。
        /// </summary>
        /// <param name="designResolution">设计分辨率组件，可为 null。</param>
        private static void ApplyDesignResolution(UIDesignResolutionComponent designResolution)
        {
            if (designResolution == null)
            {
                return;
            }

            // 等价 Unity 侧 CanvasScaler：配置写入 Window content scale，GDGUI 控件随 Viewport 拉伸自动适配。
            // ReferencePixelsPerUnit 在 Godot 无对应机制，仅作为配置保留在组件上。
            designResolution.Apply();
        }
    }
}
