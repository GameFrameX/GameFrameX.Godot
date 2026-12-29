using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace GameFrameX.AssetSystem
{
    [AssetSystemPreserve]
    public sealed class GodotHttpTransport : IProgressHttpTransport
    {
        private static readonly object s_HttpClientLock = new object();
        private static System.Net.Http.HttpClient s_HttpClient;

        private static System.Net.Http.HttpClient GetDesktopHttpClient()
        {
            var client = s_HttpClient;
            if (client != null)
            {
                return client;
            }

            lock (s_HttpClientLock)
            {
                if (s_HttpClient == null)
                {
                    s_HttpClient = new System.Net.Http.HttpClient(new HttpClientHandler
                    {
                        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                    });
                }

                return s_HttpClient;
            }
        }

        [AssetSystemPreserve]
        public async Task<HttpResponse> GetTextAsync(string requestURL, int timeout, bool appendTimeTicks, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(requestURL))
            {
                return new HttpResponse
                {
                    Success = false,
                    Error = "request url is null or empty.",
                };
            }

            try
            {
                if (TryResolveLocalFilePath(requestURL, out var localFilePath))
                {
                    return await ReadLocalTextAsync(localFilePath, cancellationToken);
                }

                if (OS.HasFeature("web") || OS.HasFeature("android") || OS.HasFeature("ios"))
                {
                    return await SendGodotHttpRequestAsync(BuildRequestURL(requestURL, appendTimeTicks), timeout, expectText: true, onProgress: null, cancellationToken);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, BuildRequestURL(requestURL, appendTimeTicks));
                using var linkedCts = CreateTimeoutToken(timeout, cancellationToken);
                using var response = await GetDesktopHttpClient().SendAsync(request, HttpCompletionOption.ResponseContentRead, linkedCts.Token);
                var body = await response.Content.ReadAsStringAsync(linkedCts.Token);
                return new HttpResponse
                {
                    Success = response.IsSuccessStatusCode,
                    StatusCode = (long)response.StatusCode,
                    Text = body,
                    Error = response.IsSuccessStatusCode ? null : response.ReasonPhrase,
                };
            }
            catch (OperationCanceledException)
            {
                return new HttpResponse
                {
                    Success = false,
                    Error = "request canceled or timeout.",
                };
            }
            catch (Exception exception)
            {
                GD.PrintErr($"[GodotHttpTransport] GetTextAsync failed url={requestURL}: {exception.GetType().Name}: {exception.Message}");
                return new HttpResponse
                {
                    Success = false,
                    Error = exception.Message,
                };
            }
        }

        [AssetSystemPreserve]
        public Task<HttpResponse> GetDataAsync(string requestURL, int timeout, bool appendTimeTicks, CancellationToken cancellationToken)
        {
            return GetDataWithProgressAsync(requestURL, timeout, appendTimeTicks, onProgress: null, cancellationToken);
        }

        [AssetSystemPreserve]
        public async Task<HttpResponse> GetDataWithProgressAsync(
            string requestURL,
            int timeout,
            bool appendTimeTicks,
            Action<long, long> onProgress,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(requestURL))
            {
                return new HttpResponse
                {
                    Success = false,
                    Error = "request url is null or empty.",
                };
            }

            try
            {
                if (TryResolveLocalFilePath(requestURL, out var localFilePath))
                {
                    var localResp = await ReadLocalDataAsync(localFilePath, cancellationToken);
                    if (localResp.Success && localResp.Data != null)
                    {
                        onProgress?.Invoke(localResp.Data.Length, localResp.Data.Length);
                    }

                    return localResp;
                }

                if (OS.HasFeature("web") || OS.HasFeature("android") || OS.HasFeature("ios"))
                {
                    return await SendGodotHttpRequestAsync(BuildRequestURL(requestURL, appendTimeTicks), timeout, expectText: false, onProgress, cancellationToken);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, BuildRequestURL(requestURL, appendTimeTicks));
                using var linkedCts = CreateTimeoutToken(timeout, cancellationToken);
                var completionOption = onProgress != null
                    ? HttpCompletionOption.ResponseHeadersRead
                    : HttpCompletionOption.ResponseContentRead;
                using var response = await GetDesktopHttpClient().SendAsync(request, completionOption, linkedCts.Token);

                byte[] data;
                if (onProgress != null && response.IsSuccessStatusCode)
                {
                    var totalBytes = response.Content.Headers.ContentLength ?? -1L;
                    using var stream = await response.Content.ReadAsStreamAsync(linkedCts.Token);
                    using var ms = totalBytes > 0 && totalBytes <= int.MaxValue
                        ? new MemoryStream((int)totalBytes)
                        : new MemoryStream();
                    var buffer = new byte[65536];
                    long downloaded = 0;
                    int read;
                    while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, linkedCts.Token)) > 0)
                    {
                        ms.Write(buffer, 0, read);
                        downloaded += read;
                        onProgress(downloaded, totalBytes);
                    }

                    data = ms.ToArray();
                    onProgress(data.Length, totalBytes > 0 ? totalBytes : data.Length);
                }
                else
                {
                    data = await response.Content.ReadAsByteArrayAsync(linkedCts.Token);
                }

                return new HttpResponse
                {
                    Success = response.IsSuccessStatusCode,
                    StatusCode = (long)response.StatusCode,
                    Data = data,
                    Error = response.IsSuccessStatusCode ? null : response.ReasonPhrase,
                };
            }
            catch (OperationCanceledException)
            {
                return new HttpResponse
                {
                    Success = false,
                    Error = "request canceled or timeout.",
                };
            }
            catch (Exception exception)
            {
                GD.PrintErr($"[GodotHttpTransport] GetDataAsync failed url={requestURL}: {exception.GetType().Name}: {exception.Message}");
                return new HttpResponse
                {
                    Success = false,
                    Error = exception.Message,
                };
            }
        }

        private static string BuildRequestURL(string requestURL, bool appendTimeTicks)
        {
            if (!appendTimeTicks)
            {
                return requestURL;
            }

            var separator = requestURL.Contains("?") ? "&" : "?";
            return $"{requestURL}{separator}time_ticks={DateTime.Now.Ticks}";
        }

        private static bool TryResolveLocalFilePath(string requestURL, out string localFilePath)
        {
            localFilePath = string.Empty;
            if (string.IsNullOrWhiteSpace(requestURL))
            {
                return false;
            }

            if (requestURL.StartsWith("res://", StringComparison.OrdinalIgnoreCase) ||
                requestURL.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
            {
                localFilePath = ProjectSettings.GlobalizePath(requestURL).Replace('\\', '/');
                return true;
            }

            if (requestURL.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                requestURL.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (requestURL.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                var path = requestURL.Substring("file://".Length);
                if (path.StartsWith("localhost/", StringComparison.OrdinalIgnoreCase))
                {
                    path = path.Substring("localhost".Length);
                }

                // Windows file:///C:/... -> C:/...
                if (path.Length >= 3 && path[0] == '/' && char.IsLetter(path[1]) && path[2] == ':')
                {
                    path = path.Substring(1);
                }

                localFilePath = path.Replace('\\', '/');
                return true;
            }

            if (Path.IsPathRooted(requestURL))
            {
                localFilePath = requestURL.Replace('\\', '/');
                return true;
            }

            return false;
        }

        private static async Task<HttpResponse> ReadLocalTextAsync(string localFilePath, CancellationToken cancellationToken)
        {
            if (!File.Exists(localFilePath))
            {
                return CreateLocalFileMissingResponse(localFilePath);
            }

            var text = await File.ReadAllTextAsync(localFilePath, Encoding.UTF8, cancellationToken);
            return new HttpResponse
            {
                Success = true,
                StatusCode = 200,
                Text = text,
            };
        }

        private static async Task<HttpResponse> ReadLocalDataAsync(string localFilePath, CancellationToken cancellationToken)
        {
            if (!File.Exists(localFilePath))
            {
                return CreateLocalFileMissingResponse(localFilePath);
            }

            var data = await File.ReadAllBytesAsync(localFilePath, cancellationToken);
            return new HttpResponse
            {
                Success = true,
                StatusCode = 200,
                Data = data,
            };
        }

        private static HttpResponse CreateLocalFileMissingResponse(string localFilePath)
        {
            return new HttpResponse
            {
                Success = false,
                StatusCode = 404,
                Error = $"local file not found: {localFilePath}",
            };
        }

        private static async Task<HttpResponse> SendGodotHttpRequestAsync(
            string url,
            int timeout,
            bool expectText,
            Action<long, long> onProgress,
            CancellationToken cancellationToken)
        {
            var sceneTree = Engine.GetMainLoop() as SceneTree;
            if (sceneTree == null || sceneTree.Root == null)
            {
                return new HttpResponse
                {
                    Success = false,
                    Error = "Godot SceneTree is not ready for HttpRequest.",
                };
            }

            var httpRequest = new HttpRequest
            {
                Name = "AssetSystemHttpRequest",
                Timeout = timeout > 0 ? timeout : 30,
            };

            var tcs = new TaskCompletionSource<HttpResponse>();
            void OnCompleted(long result, long responseCode, string[] headers, byte[] body)
            {
                if (tcs.Task.IsCompleted)
                {
                    return;
                }

                var reqResult = (HttpRequest.Result)result;
                if (reqResult != HttpRequest.Result.Success)
                {
                    tcs.TrySetResult(new HttpResponse
                    {
                        Success = false,
                        StatusCode = responseCode,
                        Error = $"HttpRequest failed: {reqResult} (code={responseCode})",
                    });
                    return;
                }

                var ok = responseCode >= 200 && responseCode < 300;
                var payload = body ?? Array.Empty<byte>();
                if (ok && onProgress != null)
                {
                    onProgress(payload.Length, payload.Length);
                }

                tcs.TrySetResult(new HttpResponse
                {
                    Success = ok,
                    StatusCode = responseCode,
                    Text = expectText ? Encoding.UTF8.GetString(payload) : null,
                    Data = expectText ? null : payload,
                    Error = ok ? null : $"HTTP {responseCode}",
                });
            }

            httpRequest.RequestCompleted += OnCompleted;
            sceneTree.Root.AddChild(httpRequest);

            CancellationTokenRegistration cancelReg = default;
            try
            {
                if (cancellationToken.CanBeCanceled)
                {
                    cancelReg = cancellationToken.Register(() => tcs.TrySetResult(new HttpResponse
                    {
                        Success = false,
                        Error = "request canceled.",
                    }));
                }

                var requestHeaders = expectText
                    ? Array.Empty<string>()
                    : new[] { "Accept: application/octet-stream" };
                var err = httpRequest.Request(url, requestHeaders, Godot.HttpClient.Method.Get);
                if (err != Error.Ok)
                {
                    return new HttpResponse
                    {
                        Success = false,
                        Error = $"HttpRequest.Request failed: {err}",
                    };
                }

                if (onProgress != null)
                {
                    long lastDownloaded = -1;
                    long lastTotal = -1;
                    while (!tcs.Task.IsCompleted && GodotObject.IsInstanceValid(httpRequest))
                    {
                        long downloaded = httpRequest.GetDownloadedBytes();
                        long total = httpRequest.GetBodySize();
                        if (downloaded != lastDownloaded || total != lastTotal)
                        {
                            lastDownloaded = downloaded;
                            lastTotal = total;
                            onProgress(downloaded, total);
                        }

                        await sceneTree.ToSignal(sceneTree, SceneTree.SignalName.ProcessFrame);
                    }
                }

                return await tcs.Task;
            }
            finally
            {
                cancelReg.Dispose();
                httpRequest.RequestCompleted -= OnCompleted;
                if (GodotObject.IsInstanceValid(httpRequest))
                {
                    httpRequest.QueueFree();
                }
            }
        }

        private static CancellationTokenSource CreateTimeoutToken(int timeout, CancellationToken cancellationToken)
        {
            var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (timeout > 0)
            {
                linkedCts.CancelAfter(TimeSpan.FromSeconds(timeout));
            }

            return linkedCts;
        }
    }
}
