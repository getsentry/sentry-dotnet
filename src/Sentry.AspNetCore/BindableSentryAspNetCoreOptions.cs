using Sentry.Extensibility;
using Sentry.Extensions.Logging;

namespace Sentry.AspNetCore;

/// <inheritdoc cref="BindableSentryOptions"/>
internal class BindableSentryAspNetCoreOptions : BindableSentryHostOptions
{
    public bool? IncludeActivityData { get; set; }
    public RequestSize? MaxRequestBodySize { get; set; }
    public bool? FlushOnCompletedRequest { get; set; }
    public bool? FlushBeforeRequestCompleted { get; set; }
    public bool? AutoRegisterTracing { get; set; }
    public bool? CaptureBlockingCalls { get; set; }
    public bool? PreferTransactionNameProvider { get; set; }
    public TunnelOptions? Tunnel { get; set; }

    public void ApplyTo(SentryAspNetCoreOptions options)
    {
        base.ApplyTo(options);
        options.IncludeActivityData = IncludeActivityData ?? options.IncludeActivityData;
        options.MaxRequestBodySize = MaxRequestBodySize ?? options.MaxRequestBodySize;
        options.FlushOnCompletedRequest = FlushOnCompletedRequest ?? options.FlushOnCompletedRequest;
        options.FlushBeforeRequestCompleted = FlushBeforeRequestCompleted ?? options.FlushBeforeRequestCompleted;
        options.AutoRegisterTracing = AutoRegisterTracing ?? options.AutoRegisterTracing;
        options.CaptureBlockingCalls = CaptureBlockingCalls ?? options.CaptureBlockingCalls;
        options.PreferTransactionNameProvider = PreferTransactionNameProvider ?? options.PreferTransactionNameProvider;
        Tunnel?.ApplyTo(options.Tunnel);
    }

    public class TunnelOptions
    {
        public bool? Enabled { get; set; }
        public List<string>? AllowedDsns { get; set; }
        public string? BasePath { get; set; }

        public void ApplyTo(SentryTunnelOptions options)
        {
            options.Enabled = Enabled ?? options.Enabled;
            options.AllowedDsns = AllowedDsns ?? options.AllowedDsns;
            options.BasePath = BasePath ?? options.BasePath;
        }
    }
}
