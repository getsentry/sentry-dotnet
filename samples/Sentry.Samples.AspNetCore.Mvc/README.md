# Sentry for ASP.NET Core MVC

An ASP.NET Core MVC app (based on `dotnet new mvc`) that shows how to add Sentry with the
[Sentry.AspNetCore](https://www.nuget.org/packages/Sentry.AspNetCore) package, and what Sentry captures when
things go wrong.

Sentry is added with a single call to `builder.UseSentry(...)` in `Program.cs`. The options are bound from the
`Sentry` section of `appsettings.json` first, then the callback in `Program.cs` sets the rest in code. Between them
they show:

- **Errors**: unhandled exceptions in controllers and views, and exceptions captured explicitly with `IHub`.
- **Logging**: `ILogger` messages become breadcrumbs (`MinimumBreadcrumbLevel`), events (`MinimumEventLevel`)
  and [structured logs](https://docs.sentry.io/platforms/dotnet/guides/aspnetcore/logs/) (`EnableLogs`).
- **Tracing**: every request is traced (`TracesSampleRate`), and a `TracesSampler` sets a different rate for one
  route.
- **Blocking call detection**: `CaptureBlockingCalls` reports sync-over-async calls, such as `Task.Wait()`, made
  on an async code path.
- **Event processors**: `ExampleEventProcessor` adds data to every event, and `SpecialExceptionProcessor` runs only
  for `SpecialException`. Both are registered with dependency injection.
- **User feedback**: a form that sends feedback, with an optional screenshot, using `SentrySdk.CaptureFeedback`.
- **Tunneling** (experimental): `ConfigureTunnel` lets a browser SDK initialized with `tunnel: true` send its events
  through this app, past ad blockers.

**See the [ASP.NET Core documentation](https://docs.sentry.io/platforms/dotnet/guides/aspnetcore/) for details on
every option.**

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

Open http://localhost:5001 and try the pages below. Each one sends something you can find in Sentry. The first
request after startup also sends a `Failed to determine the https port for redirect.` warning, because the sample
only listens on HTTP.

| Page or route | What happens | What you'll see in Sentry |
| --- | --- | --- |
| **Home** form or AJAX button (`POST /Home/PostIndex`) | Neither sends a `params` value, so a `Param is null!` warning is logged. Then two tasks throw in parallel, and the app wraps the resulting `AggregateException` in an `InvalidOperationException` that it doesn't handle. | An error with both inner exceptions, the request body, and extra data attached through `Exception.Data`, plus a warning event for `Param is null!`. |
| **Razor Exception** (`/Home/Razor`) | A warning is logged, then the view throws a `SpecialException` while it renders. | An error tagged `IsSpecial` by `SpecialExceptionProcessor`, and a warning event that has a stack trace because of `AttachStackTrace`. |
| **Explicit Capture** (`/Home/Capture`) | The action catches an exception and sends it with `IHub.CaptureException`. | A handled error with the tag and extra data set on the scope just before it. |
| **Action Throws** (`/Home/Action`) | The controller action throws. | An unhandled error with the request details. |
| **Submit Feedback** (`/home/feedback`) | You fill in a form, optionally with a screenshot. | An entry under **User Feedback**, with the screenshot attached. |
| `/home/block/true` | A blocking `Task.Wait()` call on an async method. Use `/home/block/false` to compare. | An event reporting the blocking call. |
| `/home/suppress/true` | The same blocking call, inside `SuppressBlockingDetection`. | Nothing, since detection is suppressed. `/home/suppress/false` reports it. |
| `/home/sampler` | A route the `TracesSampler` in `Program.cs` samples at 30%. | A transaction for roughly one request in three. |

Every other page is sent as a transaction too, so you can follow each one in Sentry's tracing views.

`Debug` is turned on in `appsettings.json` with `DiagnosticLevel` set to `Error`, so the SDK prints its own errors to
the console. Set `DiagnosticLevel` to `Info` to see each event the SDK captures and sends.
