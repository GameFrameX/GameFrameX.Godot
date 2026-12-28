// ==========================================================================================
//  GameFrameX 组织及其衍生项目的版权、商标、专利及其他相关权利
//  GameFrameX organization and its derivative projects' copyrights, trademarks, patents and other related rights
//  均受中华人民共和国及相关国际法律法规保护。
//  are protected by the laws of the People's Republic of China and international regulations.
//
//  使用本项目须严格遵守相应法律法规与开源许可证之规定。
//  Usage of this project must strictly comply with applicable laws, regulations, and open-source licenses.
//
//  本项目采用 MIT 许可证与 Apache License 2.0 双许可证分发，
//  This project is dual-licensed under the MIT License and Apache License 2.0,
//  完整许可证文本请参见源代码根目录下的 LICENSE 文件。
//  please refer to the LICENSE file in the source code root directory for the full license text.
//
//  禁止利用本项目实施任何危害国家安全、破坏社会秩序、
//  It is prohibited to use this project to engage in any activities that endanger national security, disrupt social order,
//  侵犯他人合法权益等法律法规所禁止的行为！
//  or infringe upon the legal rights and interests of others, as prohibited by laws and regulations!
//  因基于本项目二次开发所产生的一切法律纠纷与责任，
//  Any legal disputes or liabilities arising from secondary development based on this project
//  本组织与贡献者概不承担。
//  shall be borne solely by the developer; the project organization and contributors assume no responsibility.
//
//  GitHub 仓库：https://github.com/GameFrameX
//  GitHub Repository: https://github.com/GameFrameX
//  Gitee  仓库：https://gitee.com/GameFrameX
//  Gitee Repository: https://gitee.com/GameFrameX
//  CNB 仓库：https://cnb.cool/GameFrameX
//  CNB Repository: https://cnb.cool/GameFrameX
//  官方文档：https://gameframex.doc.alianblank.com/
//  Official Documentation: https://gameframex.doc.alianblank.com/
// ==========================================================================================

using System;
using System.Collections.Generic;
using System.Reflection;

namespace GameFrameX.Runtime
{
    /// <summary>
    /// 扫描已加载程序集中的 GameFrameX 组件和 Manager。
    /// </summary>
    public static class GameFrameXRuntimeScanner
    {
        private static readonly object s_CacheLock = new object();
        private static readonly HashSet<Assembly> s_ScannedAssemblies = new HashSet<Assembly>();
        private static readonly Dictionary<Assembly, GameFrameXRuntimeScanResult> s_PerAssemblyCache = new Dictionary<Assembly, GameFrameXRuntimeScanResult>();
        private static GameFrameXRuntimeScanResult s_CachedFullScanResult;
        private static Type[] s_PreRegisteredTypesSeed;
        private static Dictionary<Type, Func<object>> s_PreRegisteredFastFactories;
        private static Dictionary<string, Type> s_PreRegisteredTypesByFullName;
        private static bool s_UsePreRegisteredResult;

        /// <summary>
        /// 获取当前是否启用了静态预注册扫描结果（零 Assembly.GetTypes 反射开销）。
        /// </summary>
        public static bool HasPreRegisteredResult
        {
            get
            {
                lock (s_CacheLock)
                {
                    return s_UsePreRegisteredResult && s_CachedFullScanResult != null;
                }
            }
        }

        /// <summary>
        /// 使用显式预注册的类型列表构建全量运行时扫描结果缓存（跳过 Assembly.GetTypes 全量反射扫描）。
        /// </summary>
        /// <param name="knownTypes">显式预注册的组件、Manager、OptionsContributor、OverrideProvider 具体类型集合。</param>
        /// <returns>构建完成的扫描结果。</returns>
        public static GameFrameXRuntimeScanResult UsePreRegisteredTypes(IEnumerable<Type> knownTypes)
        {
            return UsePreRegisteredTypes(knownTypes, null);
        }

        /// <summary>
        /// 使用显式预注册的类型列表与零反射快速工厂字典构建全量运行时扫描结果缓存。
        /// </summary>
        /// <param name="knownTypes">显式预注册的组件、Manager、OptionsContributor、OverrideProvider 具体类型集合。</param>
        /// <param name="fastFactories">可选的直接构造委托字典（优先于 Activator.CreateInstance，消除解释器反射实例化开销）。</param>
        /// <returns>构建完成的扫描结果。</returns>
        public static GameFrameXRuntimeScanResult UsePreRegisteredTypes(
            IEnumerable<Type> knownTypes,
            IReadOnlyDictionary<Type, Func<object>> fastFactories)
        {
            if (knownTypes == null)
            {
                throw new ArgumentNullException(nameof(knownTypes));
            }

            var deduplicated = new List<Type>(36);
            var seen = new HashSet<Type>();
            var typeByFullName = new Dictionary<string, Type>(48, StringComparer.Ordinal);
            var result = new GameFrameXRuntimeScanResult();
            foreach (var type in knownTypes)
            {
                if (type == null || !seen.Add(type))
                {
                    continue;
                }

                deduplicated.Add(type);
                if (!string.IsNullOrEmpty(type.FullName))
                {
                    typeByFullName[type.FullName] = type;
                }

                ScanTypeInto(type, result);
            }

            Dictionary<Type, Func<object>> factorySnapshot = null;
            if (fastFactories != null && fastFactories.Count > 0)
            {
                factorySnapshot = new Dictionary<Type, Func<object>>(fastFactories.Count);
                foreach (var kv in fastFactories)
                {
                    if (kv.Key == null || kv.Value == null)
                    {
                        continue;
                    }

                    factorySnapshot[kv.Key] = kv.Value;
                    if (!string.IsNullOrEmpty(kv.Key.FullName))
                    {
                        typeByFullName[kv.Key.FullName] = kv.Key;
                    }
                }
            }

            lock (s_CacheLock)
            {
                s_PreRegisteredTypesSeed = deduplicated.ToArray();
                if (factorySnapshot != null)
                {
                    s_PreRegisteredFastFactories = factorySnapshot;
                }
                else if (s_PreRegisteredFastFactories != null)
                {
                    foreach (var kv in s_PreRegisteredFastFactories)
                    {
                        if (kv.Key != null && !string.IsNullOrEmpty(kv.Key.FullName))
                        {
                            typeByFullName[kv.Key.FullName] = kv.Key;
                        }
                    }
                }

                s_PreRegisteredTypesByFullName = typeByFullName;
                s_CachedFullScanResult = result;
                s_UsePreRegisteredResult = true;
                return result;
            }
        }

        /// <summary>
        /// 尝试按完整类型名解析已预注册类型（O(1) 零程序集扫描）。
        /// </summary>
        public static bool TryResolvePreRegisteredType(string fullTypeName, out Type type)
        {
            var map = s_PreRegisteredTypesByFullName;
            if (map != null && !string.IsNullOrEmpty(fullTypeName) && map.TryGetValue(fullTypeName, out type))
            {
                return true;
            }

            type = null;
            return false;
        }

        /// <summary>
        /// 检查给定类型是否已注册零反射快速工厂委托。
        /// </summary>
        public static bool TryGetFastFactory(Type type, out Func<object> factory)
        {
            var map = s_PreRegisteredFastFactories;
            if (map != null && type != null && map.TryGetValue(type, out factory) && factory != null)
            {
                return true;
            }

            factory = null;
            return false;
        }

        /// <summary>
        /// 优先通过预注册快速工厂委托直接实例化，未命中时回退 Activator.CreateInstance。
        /// </summary>
        public static object CreateInstanceFast(Type type)
        {
            if (type == null)
            {
                return null;
            }

            var map = s_PreRegisteredFastFactories;
            if (map != null && map.TryGetValue(type, out var factory) && factory != null)
            {
                return factory();
            }

            return Activator.CreateInstance(type);
        }

        /// <summary>
        /// 若此前已注册静态类型种子但缓存曾被清空（如会话重置），无需全量反射即可恢复预注册扫描结果。
        /// </summary>
        /// <returns>是否已命中或恢复预注册扫描结果。</returns>
        public static bool TryRestorePreRegisteredTypes()
        {
            Type[] seed;
            Dictionary<Type, Func<object>> factories;
            lock (s_CacheLock)
            {
                if (s_UsePreRegisteredResult && s_CachedFullScanResult != null)
                {
                    return true;
                }

                seed = s_PreRegisteredTypesSeed;
                factories = s_PreRegisteredFastFactories;
            }

            if (seed == null || seed.Length == 0)
            {
                return false;
            }

            UsePreRegisteredTypes(seed, factories);
            return true;
        }

        /// <summary>
        /// 清空运行时扫描缓存（例如热重载或测试清理需要强制重新扫描时调用）。
        /// </summary>
        public static void ClearCache()
        {
            lock (s_CacheLock)
            {
                s_ScannedAssemblies.Clear();
                s_PerAssemblyCache.Clear();
                s_CachedFullScanResult = null;
                s_UsePreRegisteredResult = false;
            }
        }

        /// <summary>
        /// 执行全量运行时扫描（当已启用静态预注册或无新增可扫描程序集加载时直接命中缓存）。
        /// </summary>
        /// <returns>扫描结果。</returns>
        public static GameFrameXRuntimeScanResult Scan()
        {
            lock (s_CacheLock)
            {
                if (s_UsePreRegisteredResult && s_CachedFullScanResult != null)
                {
                    return s_CachedFullScanResult;
                }
            }

            var assemblies = Utility.Assembly.GetAssemblies();
            lock (s_CacheLock)
            {
                if (s_UsePreRegisteredResult && s_CachedFullScanResult != null)
                {
                    return s_CachedFullScanResult;
                }

                if (s_CachedFullScanResult != null && !HasUnscannedCandidateAssembly(assemblies))
                {
                    return s_CachedFullScanResult;
                }

                var result = new GameFrameXRuntimeScanResult();
                s_ScannedAssemblies.Clear();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    var assembly = assemblies[i];
                    if (assembly == null || ShouldSkipAssembly(assembly))
                    {
                        continue;
                    }

                    s_ScannedAssemblies.Add(assembly);
                    var perAssembly = GetOrScanAssemblyNoLock(assembly);
                    MergeScanResult(perAssembly, result);
                }

                s_CachedFullScanResult = result;
                return result;
            }
        }

        /// <summary>
        /// 执行单个程序集的增量扫描：门与全量扫描一致（Editor / Tests / BCL / 引擎与工具链跳过），
        /// Manager 描述符收集口径与全量扫描共用同一条路径。
        /// </summary>
        /// <param name="assembly">要扫描的程序集。</param>
        /// <returns>扫描结果。</returns>
        public static GameFrameXRuntimeScanResult Scan(Assembly assembly)
        {
            if (assembly == null || ShouldSkipAssembly(assembly))
            {
                return new GameFrameXRuntimeScanResult();
            }

            lock (s_CacheLock)
            {
                return GetOrScanAssemblyNoLock(assembly);
            }
        }

        /// <summary>
        /// 判断程序集是否应被扫描门跳过（Editor / Tests / BCL / 引擎绑定与测试工具链），供增量注册与全量扫描共用同一口径。
        /// </summary>
        /// <param name="assembly">要判断的程序集。</param>
        /// <returns>是否跳过。</returns>
        private static volatile bool s_IsDynamicUnsupported;

        internal static bool IsDynamicAssemblySafe(Assembly assembly)
        {
            if (assembly == null || s_IsDynamicUnsupported || OperatingSystem.IsBrowser())
            {
                return false;
            }

            try
            {
                return assembly.IsDynamic;
            }
            catch (Exception)
            {
                // LeanCLR / Wasm 解释器不支持 Reflection.Emit 动态程序集且未实现 RuntimeAssembly::GetIsDynamic。
                s_IsDynamicUnsupported = true;
                return false;
            }
        }

        internal static bool ShouldSkipAssembly(Assembly assembly)
        {
            if (assembly == null || IsDynamicAssemblySafe(assembly))
            {
                return true;
            }

            string name = ExtractSimpleAssemblyName(assembly);
            if (string.IsNullOrEmpty(name))
            {
                return true;
            }

            return IsFrameworkOrToolingAssemblyName(name) || IsEditorAssemblyName(name) || IsTestAssemblyName(name);
        }

        private static bool HasUnscannedCandidateAssembly(Assembly[] assemblies)
        {
            if (assemblies == null)
            {
                return false;
            }

            int candidateCount = 0;
            for (int i = 0; i < assemblies.Length; i++)
            {
                var assembly = assemblies[i];
                if (assembly == null || ShouldSkipAssembly(assembly))
                {
                    continue;
                }

                candidateCount++;
                if (!s_ScannedAssemblies.Contains(assembly))
                {
                    return true;
                }
            }

            return candidateCount != s_ScannedAssemblies.Count;
        }

        private static GameFrameXRuntimeScanResult GetOrScanAssemblyNoLock(Assembly assembly)
        {
            if (s_PerAssemblyCache.TryGetValue(assembly, out var cached))
            {
                return cached;
            }

            var singleResult = new GameFrameXRuntimeScanResult();
            ScanAssemblyInto(assembly, singleResult);
            s_PerAssemblyCache[assembly] = singleResult;
            return singleResult;
        }

        private static void MergeScanResult(GameFrameXRuntimeScanResult source, GameFrameXRuntimeScanResult target)
        {
            for (int i = 0; i < source.ComponentTypes.Count; i++)
            {
                target.ComponentTypes.Add(source.ComponentTypes[i]);
            }

            for (int i = 0; i < source.ManagerDescriptors.Count; i++)
            {
                target.ManagerDescriptors.Add(source.ManagerDescriptors[i]);
            }

            for (int i = 0; i < source.OptionsContributorTypes.Count; i++)
            {
                target.OptionsContributorTypes.Add(source.OptionsContributorTypes[i]);
            }

            for (int i = 0; i < source.OverrideProviderTypes.Count; i++)
            {
                target.OverrideProviderTypes.Add(source.OverrideProviderTypes[i]);
            }

            for (int i = 0; i < source.Errors.Count; i++)
            {
                target.Errors.Add(source.Errors[i]);
            }
        }

        private static string ExtractSimpleAssemblyName(Assembly assembly)
        {
            string fullName = assembly.FullName;
            if (!string.IsNullOrEmpty(fullName))
            {
                int commaIndex = fullName.IndexOf(',');
                return commaIndex > 0 ? fullName.Substring(0, commaIndex).Trim() : fullName.Trim();
            }

            return assembly.GetName().Name;
        }

        private static bool IsFrameworkOrToolingAssemblyName(string name)
        {
            if (string.Equals(name, "System", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "mscorlib", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "netstandard", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "GodotSharp", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "GodotSharpEditor", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "GodotPlugins", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return name.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("GodotPlugins.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("ICSharpCode.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("LeanClr.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("Mono.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("xunit.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("nunit.", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("testhost", StringComparison.OrdinalIgnoreCase);
        }

        private static void ScanAssemblyInto(Assembly assembly, GameFrameXRuntimeScanResult result)
        {
            if (assembly == null || ShouldSkipAssembly(assembly))
            {
                return;
            }

            var types = GetLoadableTypes(assembly, result);
            foreach (var type in types)
            {
                ScanTypeInto(type, result);
            }
        }

        private static void ScanTypeInto(Type type, GameFrameXRuntimeScanResult result)
        {
            if (type == null || !type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition)
            {
                return;
            }

            if (typeof(GameFrameworkComponent).IsAssignableFrom(type))
            {
                if (type.GetCustomAttributes(typeof(GameFrameXManualStartupAttribute), false).Length <= 0)
                {
                    result.ComponentTypes.Add(type);
                }
            }

            if (typeof(IGameFrameworkModule).IsAssignableFrom(type))
            {
                AddManagerDescriptors(result, type);
            }

            if (typeof(IGameFrameXOptionsContributor).IsAssignableFrom(type))
            {
                result.OptionsContributorTypes.Add(type);
            }

            if (typeof(IGameFrameXRuntimeOverrideProvider).IsAssignableFrom(type))
            {
                result.OverrideProviderTypes.Add(type);
            }
        }

        private static bool IsEditorAssemblyName(string name)
        {
            return name.EndsWith(".Editor", StringComparison.Ordinal) ||
                   name.IndexOf("Editor", StringComparison.OrdinalIgnoreCase) >= 0 && name.StartsWith("UnityEditor", StringComparison.Ordinal);
        }

        private static bool IsTestAssemblyName(string name)
        {
            return name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) ||
                   name.IndexOf(".Tests.", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static Type[] GetLoadableTypes(Assembly assembly, GameFrameXRuntimeScanResult result)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                result.Errors.Add(Utility.Text.Format("Assembly '{0}' contains unloaded types: {1}", assembly.FullName, exception.Message));
                return exception.Types;
            }
            catch (Exception exception)
            {
                result.Errors.Add(Utility.Text.Format("Can not scan assembly '{0}': {1}", assembly.FullName, exception.Message));
                return Array.Empty<Type>();
            }
        }

        private static void AddManagerDescriptors(GameFrameXRuntimeScanResult result, Type implementationType)
        {
            var attributes = implementationType.GetCustomAttributes(typeof(GameFrameXManagerImplementationAttribute), false);
            if (attributes.Length > 0)
            {
                foreach (GameFrameXManagerImplementationAttribute attribute in attributes)
                {
                    if (IsValidManagerInterface(attribute.InterfaceType, implementationType))
                    {
                        result.ManagerDescriptors.Add(new GameFrameXRuntimeManagerDescriptor(attribute.InterfaceType, implementationType, attribute.Priority));
                    }
                }

                return;
            }

            var interfaces = implementationType.GetInterfaces();
            foreach (var interfaceType in interfaces)
            {
                if (IsValidManagerInterface(interfaceType, implementationType))
                {
                    result.ManagerDescriptors.Add(new GameFrameXRuntimeManagerDescriptor(interfaceType, implementationType, 0));
                }
            }
        }

        private static bool IsValidManagerInterface(Type interfaceType, Type implementationType)
        {
            return interfaceType != null &&
                   interfaceType.IsInterface &&
                   interfaceType.FullName != null &&
                   interfaceType.FullName.StartsWith("GameFrameX.", StringComparison.Ordinal) &&
                   !IsFrameworkContractInterface(interfaceType) &&
                   interfaceType.IsAssignableFrom(implementationType);
        }

        private static bool IsFrameworkContractInterface(Type interfaceType)
        {
            return interfaceType == typeof(IGameFrameworkModule) ||
                   interfaceType == typeof(IUpdatableModule) ||
                   interfaceType == typeof(IShutdownableModule) ||
                   interfaceType == typeof(IPrioritizedModule) ||
                   interfaceType == typeof(ILowMemoryAwareModule);
        }
    }
}
