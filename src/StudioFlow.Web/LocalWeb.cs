using System.Net;
using StudioFlow.Application.Projects;
using StudioFlow.Infrastructure;

namespace StudioFlow.Web;

public static class LocalWeb
{
    internal static int Port => int.TryParse(Environment.GetEnvironmentVariable("STUDIOFLOW_PORT"), out var custom) ? custom : 5311;

    public static WebApplication Build(string[] args, Func<Studio>? create = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ApplicationName = typeof(LocalWeb).Assembly.GetName().Name,
            ContentRootPath = Directory.GetCurrentDirectory()
        });
        var port = Port;
        if (port is < 1024 or > 65535)
        {
            throw new ArgumentException("Choose an unprivileged port from 1024 through 65535.");
        }

        builder.WebHost.ConfigureKestrel(server =>
        {
            // Host configuration must not add listeners to this local-only workbench.
            server.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
            server.AddServerHeader = false;
            server.Listen(IPAddress.Loopback, port);
        });
        builder.Services.AddSingleton(_ => create?.Invoke() ?? new Studio());
        builder.Services.AddHostedService<SetupRequests>();
        builder.Services.AddRazorPages(options => options.Conventions.AddPageRoute("/Setup/ProjectSetup", "projects/{key}/settings/refresh"));
        builder.Services.AddAntiforgery(options => options.Cookie.SameSite = SameSiteMode.Strict);
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            var req = context.Request;
            if (req.Host.Host is not ("localhost" or "127.0.0.1") || req.Host.Port != port
                || (req.Headers.Origin.Count != 0 && req.Headers.Origin != $"http://{req.Host}"))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var headers = context.Response.Headers;
            headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; object-src 'none'; form-action 'self'";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "same-origin";
            headers.CacheControl = "no-cache, no-store";
            headers.Pragma = "no-cache";
            try
            {
                await next();
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested) { }
            catch (FlowException e) when (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.WriteAsync(e.Message);
            }
        });
        app.UseStaticFiles();
        app.UseRouting();
        app.MapRazorPages();
        app.MapGet("/events/{key}", LocalChanges.Stream);
        return app;
    }
}
