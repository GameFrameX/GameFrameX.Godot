// ==========================================================================================
//  GameFrameX 组织及其衍生项目的版权、商标、专利及其他相关权利
//  GameFrameX organization and its derivative projects' copyrights, trademarks, patents, and related rights
//  均受中华人民共和国及相关国际法律法规保护。
//  are protected by the laws of the People's Republic of China and relevant international regulations.
//
//  使用本项目须严格遵守相应法律法规及开源许可证之规定。
//  Usage of this project must strictly comply with applicable laws, regulations, and open-source licenses.
//
//  本项目采用 MIT 许可证与 Apache License 2.0 双许可证分发，
//  This project is dual-licensed under the MIT License and Apache License 2.0,
//  完整许可证文本请参见源代码根目录下的 LICENSE 文件。
//  please refer to the LICENSE file in the root directory of the source code for the full license text.
//
//  禁止利用本项目实施任何危害国家安全、破坏社会秩序、
//  It is prohibited to use this project to engage in any activities that endanger national security, disrupt social order,
//  侵犯他人合法权益等法律法规所禁止的行为！
//  or infringe upon the legitimate rights and interests of others, as prohibited by laws and regulations!
//  因基于本项目二次开发所产生的一切法律纠纷与责任，
//  Any legal disputes and liabilities arising from secondary development based on this project
//  本项目组织与贡献者概不承担。
//  shall be borne solely by the developer; the project organization and contributors assume no responsibility.
//
//  GitHub 仓库：https://github.com/GameFrameX
//  GitHub Repository: https://github.com/GameFrameX
//  Gitee  仓库：https://gitee.com/GameFrameX
//  Gitee Repository:  https://gitee.com/GameFrameX
//  CNB  仓库：https://cnb.cool/GameFrameX
//  CNB Repository:  https://cnb.cool/GameFrameX
//  官方文档：https://gameframex.doc.alianblank.com/
//  Official Documentation: https://gameframex.doc.alianblank.com/
// ==========================================================================================

using System;
using System.Collections.Generic;
using System.Reflection;
using GameFrameX.Fsm.Runtime;
using GameFrameX.Runtime;
using Godot;
using Array = System.Array;

namespace GameFrameX.Procedure.Runtime
{
    /// <summary>
    /// 流程组件。
    /// </summary>
    [GameFrameXAutoComponent(-1000)]
    public sealed partial class ProcedureComponent : GameFrameworkComponent
    {
        private IProcedureManager m_ProcedureManager = null;
        private ProcedureBase m_EntranceProcedure = null;

        /// <summary>
        /// 可用流程类型名列表。
        /// </summary>
        /// <remarks>
        /// 场景序列化保留项：与 Unity 版 [SerializeField] m_AvailableProcedureTypeNames 对齐（C9 终态仍由 Inspector 多选编辑）；
        /// 入口流程与启动接管开关已迁移至 <see cref="ProcedureOptions"/> 代码注入。
        /// </remarks>
        [Export] private string[] m_AvailableProcedureTypeNames = Array.Empty<string>();

        /// <summary>
        /// 入口流程类型名（经 <see cref="ProcedureOptions"/> 启动注入；默认 null，配合 Inspector 配置的可用流程列表使用）。
        /// </summary>
        private string m_EntranceProcedureTypeName = null;

        /// <summary>
        /// 是否由 StartupRunner 接管启动流程（经 <see cref="ProcedureOptions"/> 启动注入）。
        /// </summary>
        /// <remarks>
        /// 为 true 时，本组件仅在 _Ready 中注册 IProcedureManager 模块，
        /// 不再根据 Inspector 配置自动 Initialize 与 StartProcedure，
        /// 由应用层通过 StartupRunner.Run 统一创建流程状态机并启动，
        /// 避免两处 Initialize 导致 Already exist FSM 异常。
        /// </remarks>
        private bool m_UseStartupRunner = false;


        /// <summary>
        /// 获取流程管理器是否已完成初始化。
        /// </summary>
        public bool IsInitialized
        {
            get { return m_ProcedureManager != null && m_ProcedureManager.IsInitialized; }
        }

        /// <summary>
        /// 获取当前流程管理器。
        /// </summary>
        public IProcedureManager Procedure
        {
            get { return m_ProcedureManager; }
        }

        /// <summary>
        /// 获取当前流程。
        /// </summary>
        public ProcedureBase CurrentProcedure
        {
            get { return m_ProcedureManager.CurrentProcedure; }
        }

        /// <summary>
        /// 获取当前流程持续时间。
        /// </summary>
        public float CurrentProcedureTime
        {
            get { return m_ProcedureManager.CurrentProcedureTime; }
        }

        /// <summary>
        /// 游戏框架组件初始化。
        /// </summary>
        public override void _Ready()
        {
            if (string.IsNullOrEmpty(componentType))
            {
                // 代码动态创建（LauncherAuto 场景）无场景序列化值，空值兜底默认实现，避免注册 Guard 中断
                componentType = typeof(ProcedureManager).FullName;
            }
            ImplementationComponentType = Utility.Assembly.GetType(componentType);
            InterfaceComponentType = typeof(IProcedureManager);
            if (GameFrameXOptions.TryGet<ProcedureOptions>(out var procedureOptions))
            {
                m_EntranceProcedureTypeName = procedureOptions.EntranceProcedureTypeName;
                m_UseStartupRunner = procedureOptions.UseStartupRunner;
            }

            base._Ready();
            if (!IsRuntimeComponentReady)
            {
                return;
            }

            m_ProcedureManager = GameFrameworkEntry.GetModule<IProcedureManager>();
            if (m_ProcedureManager == null)
            {
                Log.Fatal("Procedure manager is invalid.");
                return;
            }

            CallDeferred(nameof(StartProcedureInternal));
        }

        /// <summary>
        /// 启动流程。
        /// </summary>
        private void StartProcedureInternal()
        {
            if (m_UseStartupRunner)
            {
                // 由应用层 StartupRunner.Run 接管 Initialize 与 StartProcedure，本组件仅负责注册 IProcedureManager 模块。
                return;
            }

            var availableProcedureTypeNames = BuildValidProcedureTypeNames();
            if (availableProcedureTypeNames.Length == 0)
            {
                Log.Error("Available procedures are empty.");
                return;
            }

            if (string.IsNullOrWhiteSpace(m_EntranceProcedureTypeName))
            {
                Log.Error("Entrance procedure is invalid.");
                return;
            }

            if (!Array.Exists(availableProcedureTypeNames, m => string.Equals(m, m_EntranceProcedureTypeName, StringComparison.Ordinal)))
            {
                Log.Error("Entrance procedure '{0}' is not in available procedures.", m_EntranceProcedureTypeName);
                return;
            }

            m_AvailableProcedureTypeNames = availableProcedureTypeNames;
            m_EntranceProcedure = null;
            ProcedureBase[] procedures = new ProcedureBase[availableProcedureTypeNames.Length];
            for (int i = 0; i < availableProcedureTypeNames.Length; i++)
            {
                Type procedureType = Utility.Assembly.GetType(availableProcedureTypeNames[i]);
                if (procedureType == null)
                {
                    Log.Error("Can not find procedure type '{0}'.", availableProcedureTypeNames[i]);
                    return;
                }

                procedures[i] = (ProcedureBase)Activator.CreateInstance(procedureType);
                if (procedures[i] == null)
                {
                    Log.Error("Can not create procedure instance '{0}'.", availableProcedureTypeNames[i]);
                    return;
                }

                if (m_EntranceProcedureTypeName == availableProcedureTypeNames[i])
                {
                    m_EntranceProcedure = procedures[i];
                }
            }

            if (m_EntranceProcedure == null)
            {
                Log.Error("Entrance procedure is invalid.");
                return;
            }

            m_ProcedureManager.Initialize(GameFrameworkEntry.GetModule<IFsmManager>(), procedures);
            m_ProcedureManager.StartProcedure(m_EntranceProcedure.GetType());
        }

        private string[] BuildValidProcedureTypeNames()
        {
            if (m_AvailableProcedureTypeNames == null || m_AvailableProcedureTypeNames.Length == 0)
            {
                return Array.Empty<string>();
            }

            var result = new List<string>(m_AvailableProcedureTypeNames.Length);
            var deduplicate = new HashSet<string>(StringComparer.Ordinal);
            foreach (var typeName in m_AvailableProcedureTypeNames)
            {
                if (string.IsNullOrWhiteSpace(typeName))
                {
                    continue;
                }

                if (!deduplicate.Add(typeName))
                {
                    continue;
                }

                result.Add(typeName);
            }

            var autoAdded = 0;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException exception)
                {
                    types = exception.Types;
                }
                catch
                {
                    continue;
                }

                if (types == null || types.Length == 0)
                {
                    continue;
                }

                foreach (var type in types)
                {
                    if (type == null || type.IsAbstract || !typeof(ProcedureBase).IsAssignableFrom(type))
                    {
                        continue;
                    }

                    var fullName = type.FullName;
                    if (string.IsNullOrWhiteSpace(fullName) || !fullName.StartsWith("Godot.Startup.Procedure.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (deduplicate.Add(fullName))
                    {
                        result.Add(fullName);
                        autoAdded++;
                    }
                }
            }

            if (autoAdded > 0)
            {
                Log.Info("ProcedureComponent auto-added startup procedures count={0}", autoAdded);
            }

            return result.ToArray();
        }

        /// <summary>
        /// 是否存在流程。
        /// </summary>
        /// <typeparam name="T">要检查的流程类型。</typeparam>
        /// <returns>是否存在流程。</returns>
        public bool HasProcedure<T>() where T : ProcedureBase
        {
            return m_ProcedureManager.HasProcedure<T>();
        }

        /// <summary>
        /// 是否存在流程。
        /// </summary>
        /// <param name="procedureType">要检查的流程类型。</param>
        /// <returns>是否存在流程。</returns>
        public bool HasProcedure(Type procedureType)
        {
            return m_ProcedureManager.HasProcedure(procedureType);
        }

        /// <summary>
        /// 获取流程。
        /// </summary>
        /// <typeparam name="T">要获取的流程类型。</typeparam>
        /// <returns>要获取的流程。</returns>
        public ProcedureBase GetProcedure<T>() where T : ProcedureBase
        {
            return m_ProcedureManager.GetProcedure<T>();
        }

        /// <summary>
        /// 获取流程。
        /// </summary>
        /// <param name="procedureType">要获取的流程类型。</param>
        /// <returns>要获取的流程。</returns>
        public ProcedureBase GetProcedure(Type procedureType)
        {
            return m_ProcedureManager.GetProcedure(procedureType);
        }
        /// <summary>
        /// 销毁流程。
        /// </summary>
        public void DestroyProcedures()
        {
            m_ProcedureManager.DestroyProcedures();
        }

        /// <summary>
        /// 重建流程并指定新的入口流程。
        /// </summary>
        /// <param name="procedures">新的流程集合。</param>
        /// <param name="entranceProcedure">入口流程。</param>
        public void ReinitializeProcedures(ProcedureBase[] procedures, ProcedureBase entranceProcedure)
        {
            m_ProcedureManager.ReinitializeProcedures(procedures);

            if (entranceProcedure != null)
            {
                m_ProcedureManager.StartProcedure(entranceProcedure.GetType());
            }
        }

        /// <summary>
        /// 配置可用流程与入口流程（代码建链场景用；可用列表等价场景序列化 [Export] 值，入口流程等价 <see cref="ProcedureOptions.EntranceProcedureTypeName"/>）。
        /// </summary>
        /// <remarks>
        /// 必须在节点进入场景树之前调用：_Ready 触发的 StartProcedureInternal 会读取这两个配置自跑流程；
        /// 若同时经 <c>GameFrameXOptions.Configure</c> 注入了 <see cref="ProcedureOptions"/>，则注册表值在 _Ready 中优先生效。
        /// </remarks>
        public void ConfigureProcedures(string[] availableProcedureTypeNames, string entranceProcedureTypeName)
        {
            m_AvailableProcedureTypeNames = availableProcedureTypeNames ?? Array.Empty<string>();
            m_EntranceProcedureTypeName = entranceProcedureTypeName ?? string.Empty;
        }

    }
}
