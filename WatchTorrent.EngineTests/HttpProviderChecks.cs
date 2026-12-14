using System.Net;
using System.Net.Http;
using TorrentReader.Config;
using TorrentReader.Http;

static class HttpProviderChecks
{
    public static async Task RunAsync(Action<bool, string> check)
    {
        // 1. Saved clearance + Set-Cookie rotation persistence
        CloudflareClearance? persisted = null;
        var seenHeaders = new List<(string? Cookie, string? Ua, string? FetchMode)>();
        var handler1 = new StubHandler(req =>
        {
            req.Headers.TryGetValues("Cookie", out var c);
            req.Headers.TryGetValues("User-Agent", out var ua);
            req.Headers.TryGetValues("Sec-Fetch-Mode", out var fm);
            seenHeaders.Add((c != null ? string.Join("; ", c) : null, ua?.FirstOrDefault(), fm?.FirstOrDefault()));

            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body><h1>Home</h1></body></html>")
            };
            if (seenHeaders.Count == 1)
            {
                resp.Headers.TryAddWithoutValidation("Set-Cookie", "cf_clearance=rotated_456; Path=/");
            }
            return resp;
        });

        var http1 = new HttpProvider(null, handler1);
        http1.ClearanceUpdated += updated => persisted = updated;
        http1.Clearance = new CloudflareClearance("CustomUA/1.0", "bad_cookie=a,b; cf_clearance=initial_123");

        await http1.GetHtmlAsync($"{Configuration.BaseUrl}/home/");
        await http1.GetHtmlAsync($"{Configuration.BaseUrl}/home/");

        check(seenHeaders[0].Cookie?.Contains("cf_clearance=initial_123") == true, "initial cf_clearance sent despite malformed sibling cookie");
        check(seenHeaders[0].Ua == "CustomUA/1.0" && seenHeaders[0].FetchMode == "navigate", "clearance UA and browser fetch headers sent");
        check(persisted != null && persisted.Cookies.Contains("cf_clearance=rotated_456"), "Set-Cookie triggers ClearanceUpdated persistence");
        check(seenHeaders[1].Cookie?.Contains("cf_clearance=rotated_456") == true, "rotated cookie used on next request");

        // 2. Concurrent challenge triggers solver only once
        var solveCount = 0;
        var handler2 = new StubHandler(req =>
        {
            req.Headers.TryGetValues("Cookie", out var c);
            var cookie = c != null ? string.Join("; ", c) : string.Empty;
            if (!cookie.Contains("cf_clearance=fresh_abc"))
            {
                var challenge = new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent("<html><title>Just a moment...</title></html>")
                };
                challenge.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
                return challenge;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body><div>Results</div></body></html>")
            };
        });

        var http2 = new HttpProvider(async _ =>
        {
            Interlocked.Increment(ref solveCount);
            await Task.Delay(30);
            return new CloudflareClearance("BrowserUA/2.0", "cf_clearance=fresh_abc");
        }, handler2);

        var t1 = http2.GetHtmlAsync($"{Configuration.BaseUrl}/search/ubuntu/1/");
        var t2 = http2.GetHtmlAsync($"{Configuration.BaseUrl}/search/debian/1/");
        await Task.WhenAll(t1, t2);
        check(solveCount == 1, "concurrent Cloudflare challenges invoke solver only once");

        // 3. PrefetchedHtml fallback when HttpClient still hits TLS cf-mitigated after WebView pass
        var handler3 = new StubHandler(_ =>
        {
            var challenge = new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("<html><title>Just a moment...</title></html>")
            };
            challenge.Headers.TryAddWithoutValidation("cf-mitigated", "challenge");
            return challenge;
        });

        var http3 = new HttpProvider(
            _ => Task.FromResult(new CloudflareClearance("BrowserUA/3.0", "cf_clearance=tls_ok", "<html><body><main>PrefetchedOK</main></body></html>")),
            handler3);

        var doc3 = await http3.GetHtmlAsync($"{Configuration.BaseUrl}/popular-movies");
        check(doc3.DocumentNode.InnerText.Contains("PrefetchedOK"), "PrefetchedHtml rescues strict TLS cf-mitigated retry");
        check(http3.Clearance.PrefetchedHtml == null, "PrefetchedHtml is not cached across unrelated URLs");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
