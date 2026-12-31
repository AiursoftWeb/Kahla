using Aiursoft.Kahla.Services;
using Aiursoft.Kahla.Services.FileStorage;
using Microsoft.AspNetCore.Mvc;

namespace Aiursoft.Kahla.Tests;

[TestClass]
public class FileOriginPolicyTests
{
    [TestMethod]
    public void ArbitraryContentRenderingIsDisabledByDefault()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:PublicOrigin"] = "https://files.example.com",
                ["Storage:RequireDedicatedInlineOrigin"] = "true"
            })
            .Build();
        var policy = new FileDeliveryPolicy(configuration);
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("files.example.com");

        Assert.IsTrue(policy.CanRenderInline(context.Request));
        Assert.IsFalse(policy.CanRenderArbitraryContentInline(context.Request));
    }

    [TestMethod]
    public void InlineRenderingRequiresTheConfiguredFileOrigin()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:PublicOrigin"] = "https://files.example.com",
                ["Storage:RequireDedicatedInlineOrigin"] = "true",
                ["Storage:AllowArbitraryInlineOnDedicatedOrigin"] = "true"
            })
            .Build();
        var policy = new FileDeliveryPolicy(configuration);
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("app.example.com");

        Assert.IsFalse(policy.CanRenderInline(context.Request));
        Assert.IsFalse(policy.CanRenderArbitraryContentInline(context.Request));

        context.Request.Host = new HostString("files.example.com");
        Assert.IsTrue(policy.CanRenderInline(context.Request));
        Assert.IsTrue(policy.CanRenderArbitraryContentInline(context.Request));
    }

    [TestMethod]
    public void CanRenderInlineMatrix_HandlesDefaultPortsReverseProxyAndRejections()
    {
        static FileDeliveryPolicy BuildPolicy(string publicOrigin)
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Storage:PublicOrigin"] = publicOrigin,
                    ["Storage:RequireDedicatedInlineOrigin"] = "true"
                })
                .Build();
            return new FileDeliveryPolicy(configuration);
        }

        static HttpRequest BuildRequest(string scheme, string? host, string? forwardedProto = null)
        {
            var context = new DefaultHttpContext();
            context.Request.Scheme = scheme;
            if (host != null)
            {
                context.Request.Host = new HostString(host);
            }
            if (forwardedProto != null)
            {
                context.Request.Headers["X-Forwarded-Proto"] = forwardedProto;
            }
            return context.Request;
        }

        var httpsPolicy = BuildPolicy("https://files.example.com");
        var explicitHttpsPolicy = BuildPolicy("https://files.example.com:443");
        var httpPolicy = BuildPolicy("http://files.example.com");
        var explicitHttpPolicy = BuildPolicy("http://files.example.com:80");
        var customPortPolicy = BuildPolicy("https://files.example.com:8443");

        // Allowed: default 443 and explicit :443 normalization on both sides.
        Assert.IsTrue(httpsPolicy.CanRenderInline(BuildRequest("https", "files.example.com")));
        Assert.IsTrue(httpsPolicy.CanRenderInline(BuildRequest("https", "files.example.com:443")));
        Assert.IsTrue(explicitHttpsPolicy.CanRenderInline(BuildRequest("https", "files.example.com")));
        Assert.IsTrue(explicitHttpsPolicy.CanRenderInline(BuildRequest("https", "files.example.com:443")));

        // Allowed: single-hop and multi-hop reverse proxy terminating TLS (Cloudflare -> Caddy -> Swarm).
        Assert.IsTrue(httpsPolicy.CanRenderInline(BuildRequest("http", "files.example.com", "https")));
        Assert.IsTrue(httpsPolicy.CanRenderInline(BuildRequest("http", "files.example.com:443", "https")));
        Assert.IsTrue(httpsPolicy.CanRenderInline(BuildRequest("http", "files.example.com", "https, http")));
        Assert.IsTrue(httpsPolicy.CanRenderInline(BuildRequest("http", "files.example.com:443", "https, http")));

        // Allowed: default 80 and explicit :80 normalization, plus matching custom non-default port.
        Assert.IsTrue(httpPolicy.CanRenderInline(BuildRequest("http", "files.example.com")));
        Assert.IsTrue(httpPolicy.CanRenderInline(BuildRequest("http", "files.example.com:80")));
        Assert.IsTrue(explicitHttpPolicy.CanRenderInline(BuildRequest("http", "files.example.com")));
        Assert.IsTrue(explicitHttpPolicy.CanRenderInline(BuildRequest("http", "files.example.com:80")));
        Assert.IsTrue(customPortPolicy.CanRenderInline(BuildRequest("https", "files.example.com:8443")));
        Assert.IsTrue(customPortPolicy.CanRenderInline(BuildRequest("http", "files.example.com:8443", "https")));

        // Rejected: HTTP downgrade, cross-origin, cross-subdomain, port mismatch, and missing Host.
        Assert.IsFalse(httpsPolicy.CanRenderInline(BuildRequest("http", "files.example.com")));
        Assert.IsFalse(httpsPolicy.CanRenderInline(BuildRequest("http", "files.example.com", "http")));
        Assert.IsFalse(httpPolicy.CanRenderInline(BuildRequest("https", "files.example.com")));
        Assert.IsFalse(httpPolicy.CanRenderInline(BuildRequest("http", "files.example.com", "https")));
        Assert.IsFalse(httpsPolicy.CanRenderInline(BuildRequest("https", "app.example.com")));
        Assert.IsFalse(httpsPolicy.CanRenderInline(BuildRequest("https", "sub.files.example.com")));
        Assert.IsFalse(httpsPolicy.CanRenderInline(BuildRequest("https", "files.example.com:8443")));
        Assert.IsFalse(customPortPolicy.CanRenderInline(BuildRequest("https", "files.example.com")));
        Assert.IsFalse(customPortPolicy.CanRenderInline(BuildRequest("https", "files.example.com:9443")));
        Assert.IsFalse(httpsPolicy.CanRenderInline(BuildRequest("https", null)));
    }

    [TestMethod]
    public void IsolatedOriginInlineFileUsesTheMappedContentTypeWithoutRestrictiveCsp()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.html");
        File.WriteAllText(path, "<script>alert(document.domain)</script>");

        try
        {
            var context = new DefaultHttpContext();
            var controller = new TestController
            {
                ControllerContext = new ControllerContext { HttpContext = context }
            };

            var result = controller.IsolatedOriginInlineFile(path);

            var file = result as PhysicalFileResult;
            Assert.IsNotNull(file);
            Assert.AreEqual("text/html", file.ContentType);
            Assert.StartsWith("inline", context.Response.Headers.ContentDisposition.Single());
            Assert.AreEqual("nosniff", context.Response.Headers.XContentTypeOptions.Single());
            Assert.IsFalse(context.Response.Headers.ContainsKey("Content-Security-Policy"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class TestController : ControllerBase;
}
