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
    public sealed class GodotHttpTransport : IHttpTransport
    {
        private static readonly System.Net.Http.HttpClient s_HttpClient = new System.Net.Http.HttpClient(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        });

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

                if (OS.HasFeature("web"))
                {
                    return await SendGodotHttpRequestAsync(BuildRequestURL(requestURL, appendTimeTicks), timeout, expectText: true, cancellationToken);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, BuildRequestURL(requestURL, appendTimeTicks));
                using var linkedCts = CreateTimeoutToken(timeout, cancellationToken);
                using var response = await s_HttpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, linkedCts.Token);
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
                return new HttpResponse
                {
                    Success = false,
                    Error = exception.Message,
                };
            }
        }

        [AssetSystemPreserve]
        public async Task<HttpResponse> GetDataAsync(string requestURL, int timeout, bool appendTimeTicks, CancellationToken cancellationToken)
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
                    return await ReadLocalDataAsync(localFilePath, cancellationToken);
                }

                if (OS.HasFeature("web"))
                {
                    return await SendGodotHttpRequestAsync(BuildRequestURL(requestURL, appendTimeTicks), timeout, expectText: false, cancellationToken);
                }

                using var request = new HttpRequestMessage(HttpMethod.Get, BuildRequestURL(requestURL, appendTimeTicks));
                using var linkedCts = CreateTimeoutToken(timeout, cancellationToken);
                using var response = await s_HttpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, linkedCts.Token);
                var data = await response.Content.ReadAsByteArrayAsync(linkedCts.Token);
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

            if (Uri.TryCreate(requestURL, UriKind.Absolute, out var uri) && uri.IsFile)
            {
                localFilePath = uri.LocalPath.Replace('\\', '/');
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

        private static async Task<HttpResponse> SendGodotHttpRequestAsync(string url, int timeout, bool expectText, CancellationToken cancellationToken)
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
