using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace P2PNet
{
    /// <summary>
    /// UnityWebRequest 기반 <see cref="IHttpTransport"/>. 메인 스레드에서 호출해야 합니다.
    /// http:// 주소는 Player Settings의 "Allow downloads over HTTP"가 켜져 있어야 동작합니다.
    /// 개발용 http 서버에는 <see cref="HttpBackend.Auto"/>(http는 HttpClient 사용)를 쓰세요.
    /// </summary>
    public sealed class UnityWebRequestHttpTransport : IHttpTransport
    {
        public Task<HttpResponseData> SendAsync(HttpRequestData request, CancellationToken cancellationToken)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<HttpResponseData>(cancellationToken);

            UnityWebRequest www;
            UnityWebRequestAsyncOperation operation;
            try
            {
                www = new UnityWebRequest(request.Url, request.Method) { downloadHandler = new DownloadHandlerBuffer() };
                if (request.JsonBody != null)
                    www.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(request.JsonBody)) { contentType = "application/json" };
                www.SetRequestHeader("Accept", "application/json");
                if (!string.IsNullOrEmpty(request.BearerToken)) www.SetRequestHeader("Authorization", "Bearer " + request.BearerToken);
                www.timeout = Math.Max(1, (int)Math.Ceiling(request.Timeout.TotalSeconds));
            }
            catch (Exception ex)
            {
                return Task.FromResult(new HttpResponseData { StatusCode = 0, Error = ex.Message });
            }

            try
            {
                operation = www.SendWebRequest();
            }
            catch (InvalidOperationException ex)
            {
                // "Insecure connection not allowed": http:// 주소인데 Player Settings에서 HTTP를 허용하지 않음.
                www.Dispose();
                return Task.FromResult(new HttpResponseData
                {
                    StatusCode = 0,
                    Error = ex.Message + " (http:// requires 'Allow downloads over HTTP'; use https:// in release builds, HttpBackend.Auto/HttpClient only applies to http:// in the Editor, Development Builds, or loopback)",
                });
            }

            var completion = new TaskCompletionSource<HttpResponseData>();
            bool done = false;
            CancellationTokenRegistration registration = default;
            if (cancellationToken.CanBeCanceled)
            {
                // 취소 콜백은 호출자 SynchronizationContext(메인 스레드)에서 실행합니다. Abort는 메인 스레드 전용입니다.
                registration = cancellationToken.Register(() =>
                {
                    if (!done) www.Abort();
                }, useSynchronizationContext: true);
            }

            operation.completed += _ =>
            {
                done = true;
                registration.Dispose();
                try
                {
                    if (cancellationToken.IsCancellationRequested) completion.TrySetCanceled(cancellationToken);
                    else completion.TrySetResult(ToResponse(www));
                }
                finally
                {
                    www.Dispose();
                }
            };
            return completion.Task;
        }

        private static HttpResponseData ToResponse(UnityWebRequest www)
        {
            switch (www.result)
            {
                case UnityWebRequest.Result.Success:
                case UnityWebRequest.Result.ProtocolError:
                    return new HttpResponseData { StatusCode = (int)www.responseCode, Body = www.downloadHandler?.text };
                default:
                    return new HttpResponseData { StatusCode = 0, Error = string.IsNullOrEmpty(www.error) ? "network error" : www.error };
            }
        }
    }
}
