# Sentry for ASP.NET Core with Serilog

A minimal ASP.NET Core app that logs with [Serilog](https://serilog.net/) and sends those logs, and any unhandled
exceptions, to Sentry. It uses the [Sentry.AspNetCore](https://www.nuget.org/packages/Sentry.AspNetCore) and
[Sentry.Serilog](https://www.nuget.org/packages/Sentry.Serilog) packages.

Everything is in `Program.cs`:

- `SentrySdk.Init` runs before the web host is built, so a crash during startup is still captured.
  `builder.UseSentry(...)` takes over once the app is running.
- `WriteTo.Sentry(...)` adds the Sentry sink to Serilog. Debug messages and above become breadcrumbs
  (`MinimumBreadcrumbLevel`), errors and above are sent as events (`MinimumEventLevel`), and information messages
  and above are also sent as [structured logs](https://docs.sentry.io/platforms/dotnet/guides/serilog/logs/)
  (`MinimumLogLevel`).
- `o.UseSerilog()` copies properties from Serilog's `LogContext` onto Sentry events.
- Logs written through the ASP.NET Core `ILogger` go to Serilog too, so they reach Sentry the same way.
- The remaining options, such as `SendDefaultPii` and `AttachStackTrace`, are read from `appsettings.json`.

**See the [Serilog documentation](https://docs.sentry.io/platforms/dotnet/guides/serilog/) for details.**

## Running this sample

You need a DSN, which tells the SDK where to send events. No Sentry account yet?
[Sign up for free](https://sentry.io/signup/), create a .NET project and copy its DSN. Then do one of the
following:

- Set the `SENTRY_DSN` environment variable before building and running the sample:

  ```sh
  export SENTRY_DSN=https://<key>@<org>.ingest.sentry.io/<project>
  ```

- Or enter your DSN in [`samples/SamplesShared.cs`](../SamplesShared.cs) and remove the `#error` line there.

Then, from this folder:

```sh
dotnet run
```

The app listens on http://localhost:5002. Every request logs a debug message, an information message and an error,
so **each request you make sends an error event to Sentry**, carrying the first two as breadcrumbs. On top of that:

| Route | What happens | What you'll see in Sentry |
| --- | --- | --- |
| `/greetings` | Responds with `Hello, World!`. | Only the error logged for every request. |
| `/throw` | Sets a tag and extra data on the scope, logs an information message and a warning, then throws. | An unhandled exception with the `Sample` tag, the extra data, and every log message from the request as breadcrumbs. |
