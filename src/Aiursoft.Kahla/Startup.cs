using Aiursoft.AiurProtocol.Server;
using Aiursoft.CSTools.Tools;
using Aiursoft.Canon.TaskQueue;
using Aiursoft.Canon.BackgroundJobs;
using Aiursoft.Canon.ScheduledTasks;
using Aiursoft.DbTools.Switchable;
using Aiursoft.Scanner;
using Aiursoft.Kahla.Configuration;
using Aiursoft.WebTools.Abstractions.Models;
using Aiursoft.Kahla.InMemory;
using Aiursoft.Kahla.MySql;
using Aiursoft.Kahla.Services.Authentication;
using Aiursoft.Kahla.Services.BackgroundJobs;
using Aiursoft.Kahla.Services.Messages;
using Aiursoft.Kahla.Services.Push;
using Aiursoft.Kahla.Sqlite;
using Aiursoft.UiStack.Layout;
using Aiursoft.UiStack.Navigation;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc.Razor;
using Aiursoft.ClickhouseLoggerProvider;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Aiursoft.Kahla;

[ExcludeFromCodeCoverage]
public partial class Startup : IWebStartup
{
    [GeneratedRegex(@"^/app/.+-[A-Z0-9_-]{8}\.(?:js|css)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HashedAppAssetRegex();
    public void ConfigureServices(IConfiguration configuration, IWebHostEnvironment environment, IServiceCollection services)
    {
        // AppSettings.
        services.Configure<AppSettings>(configuration.GetSection("AppSettings"));

        // Support multi-hop TLS-terminating reverse proxies in Docker (e.g. Cloudflare -> Caddy -> Swarm)
        // while keeping ForwardLimit bounded so untrusted client X-Forwarded-For values cannot spoof rate-limit IPs.
        if (EntryExtends.IsInDocker())
        {
            services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor |
                                           ForwardedHeaders.XForwardedHost |
                                           ForwardedHeaders.XForwardedProto;
                options.KnownIPNetworks.Clear();
                options.KnownProxies.Clear();
                options.ForwardLimit = 2;
            });
        }

        // Relational database
        var (connectionString, dbType, allowCache) = configuration.GetDbSettings();
        services.AddSwitchableRelationalDatabase(
            dbType: EntryExtends.IsInUnitTests() ? "InMemory" : dbType,
            connectionString: connectionString,
            supportedDbs:
            [
                new MySqlSupportedDb(allowCache: allowCache, splitQuery: false),
                new SqliteSupportedDb(allowCache: allowCache, splitQuery: true),
                new InMemorySupportedDb()
            ]);

        services.AddLogging(builder =>
        {
            builder.AddClickhouse(options => configuration.GetSection("Logging:Clickhouse").Bind(options));
        });

        // Authentication and Authorization
        services.AddTemplateAuth(configuration);

        // Services
        services.AddMemoryCache();
        services.AddHttpClient();
        services.AddHttpClient("WebPush", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(5);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var host = context.DnsEndPoint.Host;
                var addresses = await Dns.GetHostAddressesAsync(host, cancellationToken);
                if (addresses.Length == 0)
                {
                    throw new HttpRequestException($"DNS resolution returned no addresses for Web Push host '{host}'.");
                }

                foreach (var address in addresses)
                {
                    if (WebPushSenderService.IsDisallowedIp(address))
                    {
                        throw new HttpRequestException($"Refused Web Push outbound connection to disallowed IP '{address}' for host '{host}'.");
                    }
                }

                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        });
        services.AddAssemblyDependencies(typeof(Startup).Assembly);
        services.AddSingleton<NavigationState<Startup>>();
        services.AddHostedService<MessageStorageShutdownHostedService>();

        // Background job infrastructure
        services.AddTaskQueueEngine();
        services.AddScheduledTaskEngine();

        // Background jobs
        services.RegisterBackgroundJob<DummyJob>();
        var orphanAvatarCleanupJob = services.RegisterBackgroundJob<OrphanAvatarCleanupJob>();
        var orphanChatStorageCleanupJob = services.RegisterBackgroundJob<OrphanChatStorageCleanupJob>();

        // Scheduled tasks (attach a schedule to any registered background job)
        services.RegisterScheduledTask(
            registration: orphanAvatarCleanupJob,
            period:     TimeSpan.FromHours(6),
            startDelay: TimeSpan.FromMinutes(5));
        services.RegisterScheduledTask(
            registration: orphanChatStorageCleanupJob,
            period:     TimeSpan.FromHours(6),
            startDelay: TimeSpan.FromMinutes(10));

        // Controllers and localization
        services.AddControllersWithViews()
            .AddAiurProtocol()
            .AddNewtonsoftJson(options =>
            {
                options.SerializerSettings.DateTimeZoneHandling = DateTimeZoneHandling.Utc;
                options.SerializerSettings.ContractResolver = new DefaultContractResolver();
            })
            .AddApplicationPart(typeof(Startup).Assembly)
            .AddApplicationPart(typeof(UiStackLayoutViewModel).Assembly)
            .AddViewLocalization(LanguageViewLocationExpanderFormat.Suffix)
            .AddDataAnnotationsLocalization();
    }

    public void Configure(WebApplication app)
    {
        app.UseExceptionHandler("/Error/Code500");
        app.UseStatusCodePagesWithReExecute("/Error/Code{0}");
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
                context.Response.Headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
                context.Response.Headers.TryAdd("Content-Security-Policy", "frame-ancestors 'self'; object-src 'none'; base-uri 'self'");
                return Task.CompletedTask;
            });

            if (context.Request.Path.Equals("/app/index.html", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers["Cache-Control"] = "no-cache";
                context.Response.Redirect("/app" + context.Request.QueryString.ToUriComponent());
                return;
            }

            await next();
        });
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = ctx =>
            {
                var path = ctx.Context.Request.Path.Value ?? string.Empty;
                if (path.Equals("/app/index.html", StringComparison.OrdinalIgnoreCase) ||
                    path.Equals("/app/sw.js", StringComparison.OrdinalIgnoreCase) ||
                    path.Equals("/app/theme-init.js", StringComparison.OrdinalIgnoreCase) ||
                    path.Equals("/app/manifest.webmanifest", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Context.Response.Headers["Cache-Control"] = "no-cache";
                }
                else if (HashedAppAssetRegex().IsMatch(path))
                {
                    ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=31536000, immutable";
                }
                else if (path.StartsWith("/app/icons/", StringComparison.OrdinalIgnoreCase) ||
                         path.StartsWith("/node_modules/@aiursoft/uistack/dist/", StringComparison.OrdinalIgnoreCase))
                {
                    ctx.Context.Response.Headers["Cache-Control"] = "public, max-age=604800";
                }
            }
        });
        app.UseRouting();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<LegalTermsEnforcementMiddleware>();
        app.UseWebSockets();
        app.MapDefaultControllerRoute();
    }
}
