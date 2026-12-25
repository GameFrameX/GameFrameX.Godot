using Godot;

namespace GameFrameX.AssetSystem
{
    /// <summary>
    /// Godot 独立帧驱动节点（独立同名文件以支持 Godot SourceGenerator 与静态脚本注册）。
    /// </summary>
    [AssetSystemPreserve]
    public partial class AssetSystemGodotDriver : Node
    {
        /// <summary>
        /// Godot 帧驱动更新入口。
        /// </summary>
        [AssetSystemPreserve]
        public override void _Process(double delta)
        {
            AssetSystem.Tick();
        }

        /// <summary>
        /// Godot 退出树时处理资源系统收尾。
        /// </summary>
        [AssetSystemPreserve]
        public override void _ExitTree()
        {
            AssetSystem.OnApplicationQuit();
        }
    }
}
