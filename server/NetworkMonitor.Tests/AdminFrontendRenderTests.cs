using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace NetworkMonitor.Tests;

public sealed class AdminFrontendRenderTests : IClassFixture<NetworkMonitorWebFactory>
{
    private readonly NetworkMonitorWebFactory _factory;

    public AdminFrontendRenderTests(NetworkMonitorWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task LoginPageAndStaticAssets_RenderSuccessfullyWithSecurityHeaders()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var loginResp = await client.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        Assert.True(loginResp.Headers.TryGetValues("Content-Security-Policy", out var cspVals));
        Assert.Contains("'nonce-", cspVals.Single());

        var loginHtml = await loginResp.Content.ReadAsStringAsync();
        Assert.Contains("name=\"theme-color\"", loginHtml);
        Assert.Contains("nm-auth-card", loginHtml);
        Assert.Contains("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"", loginHtml);
        Assert.Contains("@fontsource/fira-sans", loginHtml);

        var cssResp = await client.GetAsync("/css/site.css");
        Assert.Equal(HttpStatusCode.OK, cssResp.StatusCode);
        var css = await cssResp.Content.ReadAsStringAsync();
        Assert.Contains("--nm-bg:", css);
        Assert.DoesNotContain("transition: all", css);

        var jsResp = await client.GetAsync("/js/app.js");
        Assert.Equal(HttpStatusCode.OK, jsResp.StatusCode);
        var js = await jsResp.Content.ReadAsStringAsync();
        Assert.Contains("nm-confirm-dialog", js);
    }

    [Fact]
    public async Task AuthenticatedAdmin_AllViewsRenderOk()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        var loginPage = await client.GetStringAsync("/Account/Login");
        const string marker = "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"";
        var start = loginPage.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += marker.Length;
        var end = loginPage.IndexOf('"', start);
        var token = loginPage[start..end];

        var loginPost = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Username"] = "admin",
            ["Password"] = "AdminPass!123"
        }));
        Assert.Equal(HttpStatusCode.Redirect, loginPost.StatusCode);

        var routes = new (string Path, string ExpectedSnippet)[]
        {
            ("/", "Firewall Overview"),
            ("/", "/Logs?action=Deny"),
            ("/Devices", "Devices &amp; CLI Servers"),
            ("/Devices?tab=cli", "CLI Servers"),
            ("/Rules", "Rules &amp; Service Presets"),
            ("/Rules?tab=presets", "nm-preset-grid"),
            ("/Requests", "Approval Requests"),
            ("/Logs", "DNS Query Logs"),
            ("/Logs?action=Deny", "DNS Query Logs"),
            ("/SetupKeys", "CLI Setup Keys"),
            ("/Users", "Create User"),
            ("/Settings", "Settings &amp; NetBird Sync"),
            ("/Dashboard/Error", "Unexpected Error"),
            ("/Account/AccessDenied", "Administrator Access Required")
        };

        foreach (var (path, snippet) in routes)
        {
            var resp = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var html = await resp.Content.ReadAsStringAsync();
            Assert.Contains(snippet, html);
            Assert.Contains("nm-sidebar", html);
            Assert.Contains("id=\"main-content\"", html);
            Assert.Contains("id=\"nm-confirm-dialog\"", html);
            Assert.Contains("js/app.js", html);
        }
    }
}
