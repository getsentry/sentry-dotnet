[![Sentry](https://raw.githubusercontent.com/getsentry/sentry-dotnet/main/.assets/sentry-wordmark-dark-280x84.png)](https://sentry.io/?utm_source=github&utm_medium=logo)

_Bad software is everywhere, and we're tired of it. Sentry is on a mission to help developers write better software faster, so we can get back to enjoying technology. If you want to join us, [**check out our open positions**](https://sentry.io/careers/)._

### About Sentry DiagnosticSource

Sentry Diagnostic Source Adds additional logging capabilities to the main SDK, such as, transactions with richer contexts, including database measurements, by integrating Entity Framework Core and SQLClient.

### When shouldn't I include this package

You will not need to include this package into your project if your project matches one of the following criteria:

* Your project Targets .NET Core 3 or greater.
* Your project includes the nuget [Sentry.AspNetCore](https://www.nuget.org/packages/Sentry.AspNetCore) version 3.9.0 or greater.
* Your project includes the nuget [Sentry.AspNet](https://www.nuget.org/packages/Sentry.AspNet) version 3.9.0 or greater.

### Using Sentry DiagnosticSource

To enable it, you'll need to call `AddDiagnosticSourceIntegration` During the SDK initialization:

```csharp
using Sentry;

SentrySdk.Init( option => {
    option.Dsn = "YOUR_DSN";
    option.AddDiagnosticSourceIntegration(); //Enables the diagnostic source integration.
});

```
NOTE: This setup is not required if your project targets .NET Core 3 or Greater (such as .NET 5 or higher) or if your project includes `Sentry.AspNet` or `Sentry.AspNetCore` NuGet.

After initializing the SDK, it will subscribe to the currently implemented integrations and start creating spans once metrified events starts to get invoked.

### Known limitations

#### Errors raised while reading results aren't linked to the failing query

SqlClient only emits diagnostic events from `SqlConnection`, `SqlCommand` and `SqlTransaction`, not from `SqlDataReader`. When a command runs a batch of statements, or a statement with an `OUTPUT` clause, SQL Server can report an error only once the results are read. `ExecuteReader()` then returns successfully and the exception is thrown later by `SqlDataReader.Read()`.

In that case:

* The `db.query` span for the command finishes with an `ok` status rather than an error status.
* The exception is still captured, but Sentry can't tell which query caused it.

Entity Framework Core 7 and later is affected by default on SQL Server, because it uses `OUTPUT` clauses and batching to save changes. Microsoft has no plans to change this in SqlClient: see [dotnet/SqlClient#1839](https://github.com/dotnet/SqlClient/issues/1839).

#### SqlClient spans aren't available on .NET Framework

SqlClient doesn't emit diagnostic events on .NET Framework, so this package creates no `db.connection` or `db.query` spans for SqlClient there. See [dotnet/SqlClient#1529](https://github.com/dotnet/SqlClient/issues/1529#issuecomment-1063166442).

### Screenshots

![Transaction with database events that came from the Diagnostic Source integration](.assets/transaction_with_ds_integration.png)
![Query compiler span](.assets/db_query_compiler.png)
![Query](.assets/db_query.png)
