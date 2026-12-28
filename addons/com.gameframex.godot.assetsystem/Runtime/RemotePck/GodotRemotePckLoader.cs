using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace GameFrameX.AssetSystem
{
    /// <summary>
    /// 远程独立 PCK 资源包清单模型（对齐 pck-manifest.json 契约）。
    /// </summary>
    [AssetSystemPreserve]
    public sealed class RemotePckManifest
    {
        [JsonPropertyName("schema")]
        public int Schema { get; set; } = 1;

        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;

        [JsonPropertyName("cdn_base_url")]
        public string CdnBaseUrl { get; set; } = string.Empty;

        [JsonPropertyName("packs")]
        public List<RemotePckEntry> Packs { get; set; } = new List<RemotePckEntry>();
    }

    /// <summary>
    /// 单个远程独立 PCK 资源包元数据。
    /// </summary>
    [AssetSystemPreserve]
    public sealed class RemotePckEntry
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("res_prefix")]
        public string ResPrefix { get; set; } = string.Empty;

        [JsonPropertyName("file")]
        public string File { get; set; } = string.Empty;

        [JsonPropertyName("url")]
        public string Url { get; set; } = string.Empty;

        [JsonPropertyName("sha256")]
        public string Sha256 { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("version")]
        public string Version { get; set; } = string.Empty;
    }

    /// <summary>
    /// 远程 PCK 加载阶段。
    /// </summary>
    [AssetSystemPreserve]
    public enum RemotePckLoadStage
    {
        FetchingManifest,
        CheckingCache,
        Downloading,
        Verifying,
        Mounting,
        Completed,
    }

    /// <summary>
    /// 远程 PCK 加载进度快照。
    /// </summary>
    [AssetSystemPreserve]
    public readonly struct RemotePckProgress
    {
        public RemotePckLoadStage Stage { get; }
        public float Progress01 { get; }
        public long DownloadedBytes { get; }
        public long TotalBytes { get; }
        public string StageLabel { get; }

        public RemotePckProgress(
            RemotePckLoadStage stage,
            float progress01,
            string stageLabel,
            long downloadedBytes = 0,
            long totalBytes = 0)
        {
            Stage = stage;
            Progress01 = Math.Clamp(progress01, 0f, 1f);
            StageLabel = stageLabel ?? string.Empty;
            DownloadedBytes = Math.Max(0, downloadedBytes);
            TotalBytes = Math.Max(0, totalBytes);
        }
    }

    /// <summary>
    /// 远程 PCK 下载与挂载结果。
    /// </summary>
    [AssetSystemPreserve]
    public sealed class RemotePckMountResult
    {
        public bool Success { get; set; }
        public bool FromCache { get; set; }
        public string PackId { get; set; } = string.Empty;
        public string CacheVirtualPath { get; set; } = string.Empty;
        public string PhysicalPath { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public long Size { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    /// <summary>
    /// 通用 WebGL / 小游戏 / 桌面远程 PCK 按需下载、SHA-256 校验、user://pcks 缓存与 LoadResourcePack 挂载器。
    /// </summary>
    [AssetSystemPreserve]
    public sealed class GodotRemotePckLoader
    {
        private const string CacheDirVirtual = "user://pcks";
        private const string CacheIndexVirtual = "user://pcks/index.json";

        private readonly IHttpTransport _transport;
        private readonly Dictionary<string, string> _mountedPackPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, RemotePckMountResult> _mountedPackResults = new Dictionary<string, RemotePckMountResult>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _cachedIndex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _indexLoaded;

        public RemotePckManifest CurrentManifest { get; private set; }
        public string ManifestBaseUrl { get; private set; } = string.Empty;

        /// <summary>
        /// 可选外部持久化缓存预热钩子（例如小游戏端将本地磁盘中的 user/pcks/*.pck 按需异步读入 MEMFS user://pcks/）。
        /// </summary>
        public Func<string, Task<bool>> ExternalCacheStagerAsync { get; set; }

        /// <summary>
        /// 可选外部持久化缓存异步落盘钩子（例如小游戏端在新下载 PCK 写入 MEMFS 后立即异步落盘，避免 5 秒轮询同步刷盘卡顿）。
        /// </summary>
        public Func<string, Task> ExternalCachePersisterAsync { get; set; }

        public GodotRemotePckLoader(IHttpTransport transport = null)
        {
            _transport = transport ?? new GodotHttpTransport();
        }

        /// <summary>
        /// 从远端 URL 拉取并解析 pck-manifest.json。
        /// </summary>
        public async Task<RemotePckManifest> FetchManifestAsync(string manifestUrl, int timeoutSeconds = 20, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(manifestUrl))
            {
                throw new ArgumentException("Manifest URL is null or empty.", nameof(manifestUrl));
            }

            var response = await _transport.GetTextAsync(manifestUrl, timeoutSeconds, appendTimeTicks: true, cancellationToken);
            if (response == null || !response.Success || string.IsNullOrWhiteSpace(response.Text))
            {
                throw new InvalidOperationException($"Failed to fetch pck manifest from '{manifestUrl}': {response?.Error ?? "empty response"}");
            }

            var manifest = JsonSerializer.Deserialize<RemotePckManifest>(response.Text, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            });
            if (manifest == null || manifest.Packs == null)
            {
                throw new InvalidOperationException("Invalid pck-manifest.json payload.");
            }

            CurrentManifest = manifest;
            ManifestBaseUrl = ExtractDirectoryBaseUrl(manifestUrl);
            AssetSystemLogger.Log($"[RemotePck] Manifest loaded: version={manifest.Version}, packs={manifest.Packs.Count}");
            return manifest;
        }

        /// <summary>
        /// 按 packId 查找清单条目。
        /// </summary>
        public bool TryGetEntry(string packId, out RemotePckEntry entry)
        {
            entry = null;
            if (CurrentManifest?.Packs == null || string.IsNullOrWhiteSpace(packId))
            {
                return false;
            }

            foreach (var item in CurrentManifest.Packs)
            {
                if (item != null && string.Equals(item.Id, packId, StringComparison.OrdinalIgnoreCase))
                {
                    entry = item;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 确保指定 packId 的远程 PCK 已下载、通过 SHA-256 校验并挂载到 Godot ResourceLoader。
        /// </summary>
        public Task<RemotePckMountResult> EnsureMountedAsync(string packId, int timeoutSeconds = 60, CancellationToken cancellationToken = default)
        {
            return EnsureMountedAsync(packId, onProgress: null, timeoutSeconds, cancellationToken);
        }

        /// <summary>
        /// 确保指定 packId 的远程 PCK 已下载、通过 SHA-256 校验并挂载到 Godot ResourceLoader（支持进度回调）。
        /// </summary>
        public async Task<RemotePckMountResult> EnsureMountedAsync(
            string packId,
            Action<RemotePckProgress> onProgress,
            int timeoutSeconds = 60,
            CancellationToken cancellationToken = default)
        {
            if (!TryGetEntry(packId, out var entry))
            {
                return new RemotePckMountResult
                {
                    Success = false,
                    PackId = packId ?? string.Empty,
                    Error = $"Pack '{packId}' not found in manifest.",
                };
            }

            return await EnsureMountedAsync(entry, onProgress, timeoutSeconds, cancellationToken);
        }

        /// <summary>
        /// 确保指定条目的远程 PCK 已下载、通过 SHA-256 校验并挂载到 Godot ResourceLoader。
        /// </summary>
        public Task<RemotePckMountResult> EnsureMountedAsync(RemotePckEntry entry, int timeoutSeconds = 60, CancellationToken cancellationToken = default)
        {
            return EnsureMountedAsync(entry, onProgress: null, timeoutSeconds, cancellationToken);
        }

        /// <summary>
        /// 确保指定条目的远程 PCK 已下载、通过 SHA-256 校验并挂载到 Godot ResourceLoader（支持进度回调与会话级热命中）。
        /// </summary>
        public async Task<RemotePckMountResult> EnsureMountedAsync(
            RemotePckEntry entry,
            Action<RemotePckProgress> onProgress,
            int timeoutSeconds = 60,
            CancellationToken cancellationToken = default)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Id))
            {
                return new RemotePckMountResult
                {
                    Success = false,
                    Error = "RemotePckEntry is invalid.",
                };
            }

            var expectedSha = (entry.Sha256 ?? string.Empty).Trim().ToLowerInvariant();

            // 0. 同会话已挂载直接热命中（零磁盘 I/O、零 SHA-256、零重复 LoadResourcePack）
            if (_mountedPackResults.TryGetValue(entry.Id, out var alreadyMounted) &&
                alreadyMounted != null &&
                alreadyMounted.Success &&
                (string.IsNullOrEmpty(expectedSha) || string.Equals(alreadyMounted.Sha256, expectedSha, StringComparison.OrdinalIgnoreCase)))
            {
                onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.Completed, 1f, "资源包已就绪", alreadyMounted.Size, alreadyMounted.Size));
                return CloneAsCacheHit(alreadyMounted);
            }

            EnsureCacheDir();
            if (!_indexLoaded && !Godot.FileAccess.FileExists(CacheIndexVirtual) && ExternalCacheStagerAsync != null)
            {
                try
                {
                    await ExternalCacheStagerAsync(CacheIndexVirtual);
                }
                catch
                {
                }
            }

            LoadCacheIndexOnce();

            var sha8 = expectedSha.Length >= 8 ? expectedSha.Substring(0, 8) : "00000000";
            var cacheVirtualPath = $"{CacheDirVirtual}/{entry.Id}.{sha8}.pck";
            var physicalPath = ProjectSettings.GlobalizePath(cacheVirtualPath);

            if (!Godot.FileAccess.FileExists(cacheVirtualPath) && ExternalCacheStagerAsync != null)
            {
                onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.CheckingCache, 0.12f, "检查本地缓存..."));
                try
                {
                    await ExternalCacheStagerAsync(cacheVirtualPath);
                }
                catch (Exception stageEx)
                {
                    AssetSystemLogger.Warning($"[RemotePck] External cache stage failed for '{cacheVirtualPath}': {stageEx.Message}");
                }
            }

            // 1. 优先命中本地缓存（优先索引+体积快速校验，否则用 Godot 原生 C++ SHA-256 校验，避免托管堆大数组分配与解释器哈希卡顿）
            if (Godot.FileAccess.FileExists(cacheVirtualPath))
            {
                onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.CheckingCache, 0.25f, "读取本地缓存..."));
                var fileLen = GetVirtualFileLength(cacheVirtualPath);
                var sizeMatches = fileLen > 0 && (entry.Size <= 0 || fileLen == entry.Size);
                var trustedByIndex = sizeMatches &&
                                     _cachedIndex.TryGetValue(entry.Id, out var indexedPath) &&
                                     string.Equals(indexedPath, cacheVirtualPath, StringComparison.OrdinalIgnoreCase);

                var cacheValid = trustedByIndex;
                if (!cacheValid && sizeMatches)
                {
                    var nativeSha = TryComputeNativeSha256(cacheVirtualPath);
                    if (!string.IsNullOrEmpty(nativeSha))
                    {
                        cacheValid = string.IsNullOrEmpty(expectedSha) ||
                                     string.Equals(nativeSha, expectedSha, StringComparison.OrdinalIgnoreCase);
                    }
                    else
                    {
                        var cachedBytes = ReadVirtualFileBytes(cacheVirtualPath);
                        cacheValid = cachedBytes != null && cachedBytes.Length > 0 && VerifyHash(cachedBytes, expectedSha);
                    }
                }

                if (cacheValid)
                {
                    onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.Mounting, 0.78f, "挂载资源包...", fileLen, fileLen));
                    if (MountPack(entry.Id, cacheVirtualPath, physicalPath))
                    {
                        if (!trustedByIndex)
                        {
                            _cachedIndex[entry.Id] = cacheVirtualPath;
                            SaveCacheIndex();
                        }

                        var hitResult = new RemotePckMountResult
                        {
                            Success = true,
                            FromCache = true,
                            PackId = entry.Id,
                            CacheVirtualPath = cacheVirtualPath,
                            PhysicalPath = physicalPath,
                            Sha256 = expectedSha,
                            Size = fileLen,
                        };
                        _mountedPackResults[entry.Id] = hitResult;
                        onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.Completed, 1f, "资源包已就绪", fileLen, fileLen));
                        AssetSystemLogger.Log($"[RemotePck] Cache hit & mounted: id={entry.Id}, size={fileLen}, sha8={sha8}");
                        return hitResult;
                    }
                }
                else
                {
                    AssetSystemLogger.Warning($"[RemotePck] Cached pack corrupted, re-downloading: id={entry.Id}");
                    DeleteVirtualFileQuietly(cacheVirtualPath);
                }
            }

            // 2. 从远端下载二进制 PCK（支持实时字节进度回调）
            var downloadUrl = ResolvePackUrl(entry);
            onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.Downloading, 0.15f, "下载资源包...", 0, entry.Size));

            HttpResponse response;
            if (onProgress != null && _transport is IProgressHttpTransport progressTransport)
            {
                response = await progressTransport.GetDataWithProgressAsync(
                    downloadUrl,
                    timeoutSeconds,
                    appendTimeTicks: false,
                    (downloaded, total) =>
                    {
                        var effectiveTotal = total > 0 ? total : entry.Size;
                        var ratio = effectiveTotal > 0 ? Math.Clamp((float)downloaded / effectiveTotal, 0f, 1f) : 0f;
                        var mapped = 0.15f + ratio * 0.65f;
                        onProgress(new RemotePckProgress(RemotePckLoadStage.Downloading, mapped, "下载资源包...", downloaded, effectiveTotal));
                    },
                    cancellationToken);
            }
            else
            {
                response = await _transport.GetDataAsync(downloadUrl, timeoutSeconds, appendTimeTicks: false, cancellationToken);
            }

            if (response == null || !response.Success || response.Data == null || response.Data.Length == 0)
            {
                return new RemotePckMountResult
                {
                    Success = false,
                    PackId = entry.Id,
                    Error = $"Download failed for '{downloadUrl}': {response?.Error ?? "empty payload"}",
                };
            }

            var bytes = response.Data;
            if (entry.Size > 0 && bytes.Length != entry.Size)
            {
                return new RemotePckMountResult
                {
                    Success = false,
                    PackId = entry.Id,
                    Size = bytes.Length,
                    Error = $"Size mismatch for '{entry.Id}': expected={entry.Size}, actual={bytes.Length}",
                };
            }

            // 3. 写入临时文件，再使用原生 C++ SHA-256 校验（比 LeanCLR 解释器托管哈希快 10-50 倍），校验通过后再原子替换
            onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.Verifying, 0.84f, "校验资源包...", bytes.Length, bytes.Length));
            var tempVirtualPath = $"{cacheVirtualPath}.tmp";
            if (!WriteVirtualFileBytes(tempVirtualPath, bytes))
            {
                return new RemotePckMountResult
                {
                    Success = false,
                    PackId = entry.Id,
                    Error = $"Failed to write cache temp file: {tempVirtualPath}",
                };
            }

            var actualSha = TryComputeNativeSha256(tempVirtualPath);
            if (string.IsNullOrEmpty(actualSha))
            {
                actualSha = ComputeSha256Hex(bytes);
            }

            if (!string.IsNullOrEmpty(expectedSha) && !string.Equals(actualSha, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                DeleteVirtualFileQuietly(tempVirtualPath);
                return new RemotePckMountResult
                {
                    Success = false,
                    PackId = entry.Id,
                    Sha256 = actualSha,
                    Size = bytes.Length,
                    Error = $"SHA-256 mismatch for '{entry.Id}': expected={expectedSha}, actual={actualSha}",
                };
            }

            if (!RenameVirtualFile(tempVirtualPath, cacheVirtualPath))
            {
                DeleteVirtualFileQuietly(tempVirtualPath);
                if (!WriteVirtualFileBytes(cacheVirtualPath, bytes))
                {
                    return new RemotePckMountResult
                    {
                        Success = false,
                        PackId = entry.Id,
                        Error = $"Failed to finalize cache file: {cacheVirtualPath}",
                    };
                }
            }

            _cachedIndex[entry.Id] = cacheVirtualPath;
            SaveCacheIndex();
            TriggerExternalPersistQuietly(cacheVirtualPath);
            TriggerExternalPersistQuietly(CacheIndexVirtual);

            // 4. 挂载到 Godot ResourceLoader
            onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.Mounting, 0.92f, "挂载资源包...", bytes.Length, bytes.Length));
            if (!MountPack(entry.Id, cacheVirtualPath, physicalPath))
            {
                return new RemotePckMountResult
                {
                    Success = false,
                    PackId = entry.Id,
                    CacheVirtualPath = cacheVirtualPath,
                    PhysicalPath = physicalPath,
                    Sha256 = actualSha,
                    Size = bytes.Length,
                    Error = $"ProjectSettings.LoadResourcePack failed for '{physicalPath}'",
                };
            }

            var downloadedResult = new RemotePckMountResult
            {
                Success = true,
                FromCache = false,
                PackId = entry.Id,
                CacheVirtualPath = cacheVirtualPath,
                PhysicalPath = physicalPath,
                Sha256 = actualSha,
                Size = bytes.Length,
            };
            _mountedPackResults[entry.Id] = downloadedResult;
            onProgress?.Invoke(new RemotePckProgress(RemotePckLoadStage.Completed, 1f, "资源包已就绪", bytes.Length, bytes.Length));

            AssetSystemLogger.Log($"[RemotePck] Downloaded, verified & mounted: id={entry.Id}, size={bytes.Length}, sha8={sha8}");
            return downloadedResult;
        }

        public bool IsMounted(string packId)
        {
            return !string.IsNullOrWhiteSpace(packId) && _mountedPackPaths.ContainsKey(packId);
        }

        public bool TryGetMountedResult(string packId, out RemotePckMountResult result)
        {
            if (!string.IsNullOrWhiteSpace(packId) &&
                _mountedPackResults.TryGetValue(packId, out var cached) &&
                cached != null &&
                cached.Success)
            {
                result = CloneAsCacheHit(cached);
                return true;
            }

            result = null;
            return false;
        }

        private static RemotePckMountResult CloneAsCacheHit(RemotePckMountResult src)
        {
            return new RemotePckMountResult
            {
                Success = true,
                FromCache = true,
                PackId = src.PackId,
                CacheVirtualPath = src.CacheVirtualPath,
                PhysicalPath = src.PhysicalPath,
                Sha256 = src.Sha256,
                Size = src.Size,
            };
        }

        private void TriggerExternalPersistQuietly(string virtualPath)
        {
            var persister = ExternalCachePersisterAsync;
            if (persister == null || string.IsNullOrWhiteSpace(virtualPath))
            {
                return;
            }

            _ = InvokeExternalPersisterSafeAsync(persister, virtualPath);
        }

        private static async Task InvokeExternalPersisterSafeAsync(Func<string, Task> persister, string virtualPath)
        {
            try
            {
                var task = persister(virtualPath);
                if (task != null)
                {
                    await task;
                }
            }
            catch (Exception ex)
            {
                AssetSystemLogger.Warning($"[RemotePck] External cache persist failed for '{virtualPath}': {ex.Message}");
            }
        }

        private bool MountPack(string packId, string virtualPath, string physicalPath)
        {
            var mounted = AssetSystem.MountGodotResourcePackByPath(virtualPath, replaceFiles: true);
            if (!mounted)
            {
                mounted = ProjectSettings.LoadResourcePack(physicalPath, replaceFiles: true);
                if (mounted)
                {
                    AssetSystem.InvalidateMountedGodotResourceIndex();
                }
            }

            if (mounted)
            {
                _mountedPackPaths[packId] = physicalPath;
            }

            return mounted;
        }

        private string ResolvePackUrl(RemotePckEntry entry)
        {
            var rawUrl = !string.IsNullOrWhiteSpace(entry.Url) ? entry.Url.Trim() : (entry.File ?? string.Empty).Trim();
            if (rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return rawUrl;
            }

            var baseUrl = !string.IsNullOrWhiteSpace(CurrentManifest?.CdnBaseUrl)
                ? CurrentManifest.CdnBaseUrl.Trim()
                : ManifestBaseUrl;
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                return rawUrl;
            }

            return $"{baseUrl.TrimEnd('/')}/{rawUrl.TrimStart('/')}";
        }

        private static string ExtractDirectoryBaseUrl(string url)
        {
            var queryIdx = url.IndexOf('?');
            var clean = queryIdx >= 0 ? url.Substring(0, queryIdx) : url;
            var slashIdx = clean.LastIndexOf('/');
            return slashIdx > 0 ? clean.Substring(0, slashIdx) : clean;
        }

        public static string ComputeSha256Hex(byte[] data)
        {
            var hash = SHA256.HashData(data ?? Array.Empty<byte>());
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static bool VerifyHash(byte[] data, string expectedSha256)
        {
            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                return true;
            }

            return string.Equals(ComputeSha256Hex(data), expectedSha256, StringComparison.OrdinalIgnoreCase);
        }

        private static void EnsureCacheDir()
        {
            var physicalDir = ProjectSettings.GlobalizePath(CacheDirVirtual);
            if (!DirAccess.DirExistsAbsolute(physicalDir))
            {
                DirAccess.MakeDirRecursiveAbsolute(physicalDir);
            }
        }

        private static long GetVirtualFileLength(string virtualPath)
        {
            using var file = Godot.FileAccess.Open(virtualPath, Godot.FileAccess.ModeFlags.Read);
            return file != null ? (long)file.GetLength() : -1L;
        }

        private static string TryComputeNativeSha256(string virtualPath)
        {
            try
            {
                var sha = Godot.FileAccess.GetSha256(virtualPath);
                return string.IsNullOrWhiteSpace(sha) ? string.Empty : sha.Trim().ToLowerInvariant();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static byte[] ReadVirtualFileBytes(string virtualPath)
        {
            using var file = Godot.FileAccess.Open(virtualPath, Godot.FileAccess.ModeFlags.Read);
            if (file == null)
            {
                return null;
            }

            var len = (long)file.GetLength();
            return len > 0 ? file.GetBuffer(len) : Array.Empty<byte>();
        }

        private static bool WriteVirtualFileBytes(string virtualPath, byte[] bytes)
        {
            using var file = Godot.FileAccess.Open(virtualPath, Godot.FileAccess.ModeFlags.Write);
            if (file == null)
            {
                return false;
            }

            file.StoreBuffer(bytes);
            file.Flush();
            return true;
        }

        private static bool RenameVirtualFile(string srcVirtual, string dstVirtual)
        {
            var srcAbs = ProjectSettings.GlobalizePath(srcVirtual);
            var dstAbs = ProjectSettings.GlobalizePath(dstVirtual);
            if (Godot.FileAccess.FileExists(dstVirtual))
            {
                DirAccess.RemoveAbsolute(dstAbs);
            }

            return DirAccess.RenameAbsolute(srcAbs, dstAbs) == Error.Ok;
        }

        private static void DeleteVirtualFileQuietly(string virtualPath)
        {
            try
            {
                var abs = ProjectSettings.GlobalizePath(virtualPath);
                if (Godot.FileAccess.FileExists(virtualPath))
                {
                    DirAccess.RemoveAbsolute(abs);
                }
            }
            catch
            {
            }
        }

        private void LoadCacheIndexOnce()
        {
            if (_indexLoaded)
            {
                return;
            }

            _indexLoaded = true;
            if (!Godot.FileAccess.FileExists(CacheIndexVirtual))
            {
                return;
            }

            try
            {
                var bytes = ReadVirtualFileBytes(CacheIndexVirtual);
                if (bytes == null || bytes.Length == 0)
                {
                    return;
                }

                var text = Encoding.UTF8.GetString(bytes);
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(text);
                if (parsed == null)
                {
                    return;
                }

                foreach (var kv in parsed)
                {
                    _cachedIndex[kv.Key] = kv.Value;
                }
            }
            catch
            {
            }
        }

        private void SaveCacheIndex()
        {
            try
            {
                var json = JsonSerializer.Serialize(_cachedIndex);
                WriteVirtualFileBytes(CacheIndexVirtual, Encoding.UTF8.GetBytes(json));
            }
            catch
            {
            }
        }
    }
}
