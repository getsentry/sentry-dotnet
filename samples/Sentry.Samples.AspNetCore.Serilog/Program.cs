using Sentry.Serilog;
using Serilog;
using Serilog.Events;

namespace Sentry.Samples.AspNetCore.Serilog;

public class Program
{
    public static int Main(string[] args)
    {
        // UseSentry below only starts Sentry once the app is running. Initializing it here as well captures crashes
        // during startup, until UseSentry takes over: https://docs.sentry.io/platforms/dotnet/guides/serilog/#capturing-startup-crashes
        using var _ = SentrySdk.Init(o =>
        {
#if !SENTRY_DSN_DEFINED_IN_ENV
            o.Dsn = SamplesShared.Dsn;
#else
            o.Dsn = EnvironmentVariables.Dsn;
#endif
            o.UseSerilog();
        });

        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console()
            .WriteTo.Sentry()
            .CreateBootstrapLogger();

        try
        {
            BuildWebApp(args).Run();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application terminated unexpectedly");
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    public static WebApplication BuildWebApp(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Host.UseSerilog((_, c) =>
            c.Enrich.FromLogContext()
                .MinimumLevel.Debug()
                .WriteTo.Console()
                // Configure Serilog to send logs to Sentry. This only configures the sink: it does not initialize Sentry.
                .WriteTo.Sentry(s =>
                {
                    // Sets the minimum log level required to add a log message as breadcrumb
                    s.MinimumBreadcrumbLevel = LogEventLevel.Debug;
                    // Set the minimum level for messages to be sent out as events to Sentry
                    s.MinimumEventLevel = LogEventLevel.Error;
                    // Set the minimum level for messages to be sent to Sentry Logs (every level by default).
                    // This doesn't affect breadcrumbs and events. To send no logs:
                    // - Serilog 3.0 and later: s.MinimumLogLevel = LevelAlias.Off
                    // - Serilog 2.x: pass minimumLogLevel: "Off" to WriteTo.Sentry instead of using this callback
                    // - appsettings.json, any version: "minimumLogLevel": "Off" in the arguments of the sink
                    s.MinimumLogLevel = LogEventLevel.Information;
                }));

        // Add the Sentry integration.
        // Most options can be defined via binding configuration (including `appsettings.json` as we do here)
        // or coded explicitly, in the options callback below (as we do with the DSN and Serilog log context)
        builder.UseSentry(o =>
        {
#if !SENTRY_DSN_DEFINED_IN_ENV
            o.Dsn = SamplesShared.Dsn;
#else
            o.Dsn = EnvironmentVariables.Dsn;
#endif
            // Apply properties from the Serilog LogContext to Sentry events
            o.UseSerilog();
        });

        // The App:
        var webApplication = builder.Build();
        Configure(webApplication);

        return webApplication;
    }

    private static void Configure(IApplicationBuilder app)
    {
        // An example ASP.NET Core middleware that throws an
        // exception when serving a request to path: /throw
        app.Use(async (context, next) =>
        {
            // See MinimumBreadcrumbLevel set at the Serilog configuration above
            Log.Logger.Debug("Static Serilog logger debug log stored as breadcrumbs.");

            var log = context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger<Program>();

            log.LogInformation("Handling some request...");

            // Sends an event which includes the info and debug messages above
            Log.Logger.Error("Logging using static Serilog directly also goes to Sentry.");

            if (context.Request.Path == "/greetings")
            {
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync("Hello, World!");
            }
            else if (context.Request.Path == "/throw")
            {
                var hub = context.RequestServices.GetRequiredService<IHub>();
                hub.ConfigureScope(s =>
                {
                    // More data can be added to the scope like this:
                    s.SetTag("Sample", "ASP.NET Core"); // indexed by Sentry
                    s.SetExtra("Extra!", "Some extra information");
                });

                // Logging through the ASP.NET Core `ILogger` while using Serilog
                log.LogInformation("Logging info...");
                log.LogWarning("Logging some warning!");

                // The following exception will be captured by the SDK and the event
                // will include the Log messages and any custom scope modifications
                // as exemplified above.
                throw new Exception("An exception thrown from the ASP.NET Core pipeline");
            }
            else
            {
                await next();
            }
        });
    }
}
