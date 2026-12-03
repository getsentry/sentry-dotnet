using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Context.Propagation;
using OpenTelemetry.Trace;
using Sentry.Extensibility;

namespace Sentry.OpenTelemetry;

/// <summary>
/// Contains extension methods for the <see cref="TracerProviderBuilder"/> class.
/// </summary>
public static class TracerProviderBuilderExtensions
{
    internal const string ObsoleteAddSentry =
        "Use AddSentryOtlpExporter from the Sentry.OpenTelemetry.Exporter package instead. " +
        "This method will be removed in future versions.";

    /// <summary>
    /// <para>
    /// Ensures OpenTelemetry trace information is sent to Sentry. OpenTelemetry spans will be converted to Sentry spans
    /// using a span processor.
    /// </para>
    /// <para>
    /// Note that if you use this method to configure the trace builder, you will also need to call
    /// <see cref="SentryOptionsExtensions.UseOpenTelemetry(SentryOptions, bool)"/> when initialising Sentry, for Sentry
    /// to work properly with OpenTelemetry.
    /// </para>
    /// </summary>
    /// <param name="tracerProviderBuilder">The <see cref="TracerProviderBuilder"/>.</param>
    /// <param name="defaultTextMapPropagator">
    ///     <para>The default TextMapPropagator to be used by OpenTelemetry.</para>
    ///     <para>
    ///         If this parameter is not supplied, the <see cref="SentryPropagator"/> will be used, which propagates the
    ///         baggage header as well as Sentry trace headers.
    ///     </para>
    ///     <para>
    ///         The <see cref="SentryPropagator"/> is required for Sentry's OpenTelemetry integration to work but you
    ///         could wrap this in a <see cref="CompositeTextMapPropagator"/> if you needed other propagators as well.
    ///     </para>
    /// </param>
    /// <returns>The supplied <see cref="TracerProviderBuilder"/> for chaining.</returns>
    /// <remarks>
    /// The user and span attributes this integration collects don't follow
    /// <see cref="SentryOptions.ConfigureDataCollection()"/>. It sets the user from ASP.NET Core only when
    /// <see cref="SentryOptions.SendDefaultPii"/> is <c>true</c>, replaces sensitive URL query values on spans using the
    /// default deny list, and sends all other span attributes as they are.
    /// </remarks>
    [Obsolete(ObsoleteAddSentry)]
    public static TracerProviderBuilder AddSentry(this TracerProviderBuilder tracerProviderBuilder,
        TextMapPropagator? defaultTextMapPropagator = null)
    {
        defaultTextMapPropagator ??= new SentryPropagator();
        Sdk.SetDefaultTextMapPropagator(defaultTextMapPropagator);
        return tracerProviderBuilder.AddProcessor(ImplementationFactory);
    }

    internal static BaseProcessor<Activity> ImplementationFactory(IServiceProvider services)
    {
        List<IOpenTelemetryEnricher> enrichers = [];

        // AspNetCoreEnricher
        var userFactory = services.GetService<ISentryUserFactory>();
        if (userFactory is not null)
        {
            enrichers.Add(new AspNetCoreEnricher(userFactory));
        }

        var hub = services.GetService<IHub>() ?? SentrySdk.CurrentHub;
        if (hub.IsEnabled)
        {
            return new SentrySpanProcessor(hub, enrichers);
        }

        var logger = services.GetService<IDiagnosticLogger>();
        logger?.LogWarning("Sentry is disabled so no OpenTelemetry spans will be sent to Sentry.");
        return DisabledSpanProcessor.Instance;
    }
}
