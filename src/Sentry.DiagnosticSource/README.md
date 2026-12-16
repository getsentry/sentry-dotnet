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

#### Errors raised while reading results leave the query span `ok`

SqlClient only emits diagnostic events from `SqlConnection`, `SqlCommand` and `SqlTransaction`, not from `SqlDataReader`. When SQL Server reports an error after it has started returning results, `ExecuteReader()` returns successfully and the exception is thrown later, by `SqlDataReader.Read()` or `NextResult()`. That happens with a statement that has an `OUTPUT` clause, a statement that follows one that returns rows, or a `SELECT` that fails on a row.

In that case, the `db.query` span for the command finishes with an `ok` status rather than an error status.

Entity Framework Core 7 and later is affected by default on SQL Server, because it saves changes with `OUTPUT` clauses. Microsoft has no plans to change this in SqlClient: see [dotnet/SqlClient#1839](https://github.com/dotnet/SqlClient/issues/1839).

#### SqlClient spans on .NET Framework need Microsoft.Data.SqlClient 7.0 or later

On .NET Framework, SqlClient emits the diagnostic events this package listens to from Microsoft.Data.SqlClient 7.0 onwards. Earlier versions of Microsoft.Data.SqlClient, and `System.Data.SqlClient`, don't emit them there, so this package can't create SqlClient's `db.connection` or `db.query` spans for them. Entity Framework Core's own `db.connection` and `db.query` spans aren't affected.

### Screenshots

![Transaction with database events that came from the Diagnostic Source integration](.assets/transaction_with_ds_integration.png)
![Query compiler span](.assets/db_query_compiler.png)
![Query](.assets/db_query.png)
