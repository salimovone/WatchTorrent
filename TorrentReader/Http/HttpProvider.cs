using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HtmlAgilityPack;
using Newtonsoft.Json;
using TorrentReader.Config;

namespace TorrentReader.Http
{
    /// <summary>
    /// Barcha so'rovlar uchun bitta HttpClient. Cloudflare challenge aniqlansa,
    /// solver (WebView) chaqiriladi, cookie va User-Agent saqlanadi va so'rov qayta yuboriladi.
    /// </summary>
    internal class HttpProvider : IHttpProvider
    {
        private const string WindowsUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";

        private const string LinuxUserAgent =
            "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Safari/537.36";

        private const string MobileUserAgent =
            "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/134.0.0.0 Mobile Safari/537.36";

        private readonly Func<Uri, Task<CloudflareClearance>> _solver;
        private readonly SemaphoreSlim _solveLock = new SemaphoreSlim(1, 1);
        private readonly CookieContainer _cookies = new CookieContainer();
        private readonly HttpClient _httpClient;
        private readonly bool _managesCookiesManually;

        private volatile CloudflareClearance _clearance;

        public HttpProvider(Func<Uri, Task<CloudflareClearance>> solver = null)
            : this(solver, null)
        {
        }

        internal HttpProvider(Func<Uri, Task<CloudflareClearance>> solver, HttpMessageHandler customHandler)
        {
            _solver = solver;

            HttpMessageHandler handler;
            if (customHandler != null)
            {
                handler = customHandler;
                _managesCookiesManually = true;
            }
            else
            {
                // HttpClientHandler MAUI'da platformaning native handleriga (Android: AndroidMessageHandler) o'tadi.
                handler = new HttpClientHandler
                {
                    CookieContainer = _cookies,
                    UseCookies = true,
                    AutomaticDecompression = DecompressionMethods.All
                };
            }

            _httpClient = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(30),
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrHigher
            };
        }

        public event Action<CloudflareClearance> ClearanceUpdated;

        public CloudflareClearance Clearance
        {
            get => _clearance;
            set
            {
                var baseUri = new Uri(Configuration.BaseUrl);
                var normalized = NormalizeClearance(value);
                if (normalized != null)
                {
                    AddCookies(baseUri, normalized.Cookies);
                }

                _clearance = normalized;
            }
        }

        public async Task<HtmlDocument> GetHtmlAsync(string url)
        {
            var html = await GetStringAsync(new Uri(url)).ConfigureAwait(false);

            var document = new HtmlDocument();
            document.LoadHtml(html);

            return document;
        }

        public async Task<IReadOnlyList<TEntity>> GetAsync<TEntity>(string relativeUrl) where TEntity : class
        {
            var jsonBody = await GetStringAsync(new Uri($"{Configuration.BaseUrl}{relativeUrl}")).ConfigureAwait(false);

            return JsonConvert.DeserializeObject<IReadOnlyList<TEntity>>(jsonBody);
        }

        private async Task<string> GetStringAsync(Uri url)
        {
            var clearanceBefore = _clearance;

            var body = await SendAsync(url).ConfigureAwait(false);

            if (body != null)
            {
                return body;
            }

            if (_solver == null)
            {
                throw new CloudflareChallengeException(url);
            }

            string prefetchedHtml = null;

            await _solveLock.WaitAsync().ConfigureAwait(false);

            try
            {
                // Parallel so'rovlardan biri allaqachon hal qilgan bo'lsa, WebView qayta ochilmaydi.
                if (ReferenceEquals(_clearance, clearanceBefore))
                {
                    var solved = await _solver(url).ConfigureAwait(false) ?? throw new CloudflareChallengeException(url);
                    prefetchedHtml = solved.PrefetchedHtml;
                    ApplyClearance(url, solved);
                }
            }
            finally
            {
                _solveLock.Release();
            }

            var retried = await SendAsync(url).ConfigureAwait(false);
            if (retried != null)
            {
                return retried;
            }

            // Agar .NET HttpClient TLS/HTTP2 barmoq izi tufayli 403 bersa ham, WebView yuklagan tayyor HTML dan foydalanamiz.
            if (!string.IsNullOrWhiteSpace(prefetchedHtml)
                && prefetchedHtml.IndexOf('<') >= 0
                && !LooksLikeChallengeHtml(prefetchedHtml))
            {
                return prefetchedHtml;
            }

            throw new CloudflareChallengeException(url);
        }

        /// <summary>Sahifa matnini qaytaradi, Cloudflare challenge bo'lsa null.</summary>
        private async Task<string> SendAsync(Uri url)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                var userAgent = !string.IsNullOrWhiteSpace(_clearance?.UserAgent)
                    ? _clearance.UserAgent
                    : GetDefaultUserAgent();

                request.Version = HttpVersion.Version20;
                request.VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher;
                request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
                request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
                request.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
                request.Headers.TryAddWithoutValidation("Upgrade-Insecure-Requests", "1");
                request.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "document");
                request.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "navigate");
                request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "none");
                request.Headers.TryAddWithoutValidation("Sec-Fetch-User", "?1");

                if (_managesCookiesManually)
                {
                    var cookieHeader = _cookies.GetCookieHeader(url);
                    if (!string.IsNullOrEmpty(cookieHeader))
                    {
                        request.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                    }
                }

                using (var response = await _httpClient.SendAsync(request).ConfigureAwait(false))
                {
                    if (_managesCookiesManually && response.Headers.TryGetValues("Set-Cookie", out var setCookies))
                    {
                        foreach (var header in setCookies)
                        {
                            try { _cookies.SetCookies(url, header); } catch { }
                        }
                    }

                    var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

                    if (IsChallenge(response, body))
                    {
                        return null;
                    }

                    response.EnsureSuccessStatusCode();
                    SyncUpdatedCookies(url, userAgent, response);

                    return body;
                }
            }
        }

        private void SyncUpdatedCookies(Uri url, string userAgent, HttpResponseMessage response)
        {
            var latestCookies = _cookies.GetCookieHeader(url);
            if (string.IsNullOrWhiteSpace(latestCookies))
            {
                return;
            }

            // Set-Cookie kelganida yoki cookie tarkibi o'zgarganda diskdagi saqlangan tokenlarni ham yangilab boramiz.
            var hasSetCookie = response.Headers.Contains("Set-Cookie");
            if (!hasSetCookie && string.Equals(latestCookies, _clearance?.Cookies, StringComparison.Ordinal))
            {
                return;
            }

            if (string.Equals(latestCookies, _clearance?.Cookies, StringComparison.Ordinal)
                && string.Equals(userAgent, _clearance?.UserAgent, StringComparison.Ordinal))
            {
                return;
            }

            var updated = new CloudflareClearance(userAgent, latestCookies);
            _clearance = updated;
            ClearanceUpdated?.Invoke(updated);
        }

        private void ApplyClearance(Uri url, CloudflareClearance solved)
        {
            var normalized = NormalizeClearance(solved);
            if (normalized == null)
            {
                return;
            }

            var baseUri = new Uri(Configuration.BaseUrl);
            AddCookies(baseUri, normalized.Cookies);
            if (!string.Equals(url.Authority, baseUri.Authority, StringComparison.OrdinalIgnoreCase))
            {
                AddCookies(url, normalized.Cookies);
            }

            _clearance = normalized;
        }

        private static CloudflareClearance NormalizeClearance(CloudflareClearance clearance)
        {
            if (clearance == null)
            {
                return null;
            }

            // PrefetchedHtml faqat o'sha so'rov uchun — xotirada va diskda saqlanmaydi.
            return string.IsNullOrEmpty(clearance.PrefetchedHtml)
                ? clearance
                : new CloudflareClearance(clearance.UserAgent, clearance.Cookies ?? string.Empty);
        }

        private static string GetDefaultUserAgent()
        {
            if (OperatingSystem.IsWindows())
            {
                return WindowsUserAgent;
            }

            if (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
            {
                return LinuxUserAgent;
            }

            return MobileUserAgent;
        }

        private static bool IsChallenge(HttpResponseMessage response, string body)
        {
            if (response.Headers.Contains("cf-mitigated"))
            {
                return true;
            }

            var status = (int)response.StatusCode;

            return (status == 403 || status == 503) && LooksLikeChallengeHtml(body);
        }

        internal static bool LooksLikeChallengeHtml(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return false;
            }

            return body.Contains("challenge-platform", StringComparison.Ordinal)
                || body.Contains("challenge-error-text", StringComparison.Ordinal)
                || body.Contains("_cf_chl_opt", StringComparison.Ordinal)
                || body.Contains("Just a moment...", StringComparison.OrdinalIgnoreCase);
        }

        internal CookieContainer CookieContainer => _cookies;

        private void AddCookies(Uri targetUri, string cookies)
        {
            if (string.IsNullOrWhiteSpace(cookies))
            {
                return;
            }

            foreach (var pair in cookies.Split(';'))
            {
                var separatorIndex = pair.IndexOf('=');
                if (separatorIndex <= 0)
                {
                    continue;
                }

                var name = pair.Substring(0, separatorIndex).Trim();
                var value = pair.Substring(separatorIndex + 1).Trim();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                // Bitta noto'g'ri cookie qolgan haqiqiy cf_clearance cookie'larini tushirib yubormasligi kerak.
                try
                {
                    _cookies.Add(targetUri, new Cookie(name, value, "/", targetUri.Host));
                }
                catch (CookieException)
                {
                    try
                    {
                        var quoted = value.StartsWith("\"") && value.EndsWith("\"") ? value : $"\"{value}\"";
                        _cookies.Add(targetUri, new Cookie(name, quoted, "/", targetUri.Host));
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
