using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace P2PNet
{
    /// <summary>HTTP 요청 (JSON 본문).</summary>
    public sealed class HttpRequestData
    {
        public string Method = "GET";
        public string Url;
        public string JsonBody;
        public string BearerToken;
        public TimeSpan Timeout = TimeSpan.FromSeconds(15);
    }

    /// <summary>HTTP 응답. StatusCode 0은 네트워크 오류입니다.</summary>
    public sealed class HttpResponseData
    {
        public int StatusCode;
        public string Body;
        public string Error;

        public bool IsSuccess => StatusCode >= 200 && StatusCode < 300;
    }

    /// <summary>
    /// HTTP 구현 추상화. Core/테스트/CLI는 <see cref="HttpClientTransport"/>, Unity는 UnityWebRequest 구현을 씁니다.
    /// 구현은 예외 대신 StatusCode 0과 Error로 네트워크 오류를 알려야 합니다.
    /// </summary>
    public interface IHttpTransport
    {
        Task<HttpResponseData> SendAsync(HttpRequestData request, CancellationToken cancellationToken);
    }

    /// <summary>System.Net.Http.HttpClient 기반 구현.</summary>
    public sealed class HttpClientTransport : IHttpTransport, IDisposable
    {
        private readonly HttpClient _client;
        private readonly bool _ownsClient;

        public HttpClientTransport() : this(new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan }, true) { }

        /// <param name="client">재사용할 HttpClient. 요청별 타임아웃은 HttpRequestData.Timeout으로 적용합니다.</param>
        public HttpClientTransport(HttpClient client, bool ownsClient = false)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _ownsClient = ownsClient;
        }

        public async Task<HttpResponseData> SendAsync(HttpRequestData request, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(request.Timeout);
            using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
            if (request.JsonBody != null)
                message.Content = new StringContent(request.JsonBody, Encoding.UTF8, "application/json");
            if (!string.IsNullOrEmpty(request.BearerToken))
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.BearerToken);
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            try
            {
                using var response = await _client.SendAsync(message, timeout.Token);
                string body = response.Content == null ? null : await response.Content.ReadAsStringAsync();
                return new HttpResponseData { StatusCode = (int)response.StatusCode, Body = body };
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new HttpResponseData { StatusCode = 0, Error = "request timed out" };
            }
            catch (HttpRequestException ex)
            {
                return new HttpResponseData { StatusCode = 0, Error = ex.Message };
            }
        }

        public void Dispose()
        {
            if (_ownsClient) _client.Dispose();
        }
    }
}
