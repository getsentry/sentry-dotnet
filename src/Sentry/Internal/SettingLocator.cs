using Sentry.Extensibility;
using Sentry.Internal.Extensions;

namespace Sentry.Internal;

/// <summary>
/// Exposes settings that are read from multiple places, such as environment variables, options, attributes, or defaults.
/// </summary>
internal class SettingLocator
{
    private readonly SentryOptions _options;

    public SettingLocator(SentryOptions options)
    {
        _options = options;
    }

    public Assembly? AssemblyForAttributes { get; protected set; } = Assembly.GetEntryAssembly();

    // IMPORTANT: This method has the only usage of Environment.GetEnvironmentVariable in the entire solution.
    // All callers should go through this method.  Overriding this method thus allows one place for mocking environment variables.
    public virtual string? GetEnvironmentVariable(string variable) => Environment.GetEnvironmentVariable(variable);

    /*
     * In all cases, the order of precedence is:
     *  1. A value already assigned to a SentryOptions property
     *  2. A value set in an environment variable
     *  3. A value from an assembly attribute, when applicable
     *  4. A default value, when applicable
     *
     *  Except when already assigned, any non-null value resolved should be assigned to the SentryOptions property.
     */

    public string GetDsn()
    {
        // For DSN only

        if (!string.IsNullOrEmpty(_options.Dsn))
        {
            _options.LogDebug("DSN read from options: {0}", _options.Dsn);
            return _options.Dsn;
        }

        var dsn = GetEnvironmentVariable(Constants.DsnEnvironmentVariable);
        if (dsn is not null)
        {
            _options.LogDebug("DSN read from environment variable: {0}", dsn);
        }

        dsn ??= AssemblyForAttributes?.GetCustomAttribute<DsnAttribute>()?.Dsn;
        if (dsn is not null)
        {
            _options.LogDebug("DSN read from assembly attribute: {0}", dsn);
        }

        _options.LogDebug("AssemblyForAttributes is {0}", AssemblyForAttributes?.FullName);

        // If there has been no DSN provided (`null`) and none has been found in the environment we consider this a
        // failed configuration and throw
        // By conventions, skip this if the DSN is not `null` i.e. `string.Empty`
        if (_options.Dsn is null && dsn is null)
        {
            throw new ArgumentNullException("You must supply a DSN to use Sentry." +
                                            "To disable Sentry, pass an empty string: \"\"." +
                                            "See https://docs.sentry.io/platforms/dotnet/configuration/options/#dsn");
        }

        // Overwriting the `string.Empty` with the DSN found in the environment
        if (dsn is not null)
        {
            _options.Dsn = dsn;
        }

        Debug.Assert(_options.Dsn != null, "Dsn can't be null at this point based on the rules above");
        return _options.Dsn!;
    }

    /// <summary>
    /// Probes the same sources as <see cref="GetDsn"/> without throwing or assigning to the options. Returns
    /// <see langword="null"/> when nothing is configured, or when the nearest source disables Sentry with an empty DSN.
    /// </summary>
    internal string? TryGetDsn()
    {
        if (_options.Dsn is { } optionsDsn)
        {
            return optionsDsn.NullIfWhitespace();
        }

        if (GetEnvironmentVariable(Constants.DsnEnvironmentVariable) is { } environmentDsn)
        {
            return environmentDsn.NullIfWhitespace();
        }

        return AssemblyForAttributes?.GetCustomAttribute<DsnAttribute>()?.Dsn.NullIfWhitespace();
    }

    public string GetEnvironment() => GetEnvironment(true)!;

    public string? GetEnvironment(bool useDefaultIfNotFound)
    {
        var environment = _options.Environment;
        if (!string.IsNullOrWhiteSpace(environment))
        {
            return environment;
        }

        environment = GetEnvironmentVariable(Constants.EnvironmentEnvironmentVariable).NullIfWhitespace();

        if (useDefaultIfNotFound)
        {
            environment ??= Debugger.IsAttached
                ? Constants.DebugEnvironmentSetting
                : Constants.ProductionEnvironmentSetting;
        }
        else if (environment == null)
        {
            return null;
        }

        _options.Environment = environment;
        return environment;
    }

    public string? GetRelease()
    {
        var release = _options.Release;
        if (!string.IsNullOrWhiteSpace(release))
        {
            return release;
        }

        release = GetEnvironmentVariable(Constants.ReleaseEnvironmentVariable).NullIfWhitespace()
                  ?? ApplicationVersionLocator.GetCurrent(AssemblyForAttributes);

        _options.Release = release;
        return release;
    }

    public void ResolveSpotlight()
    {
        var value = GetEnvironmentVariable(Constants.SpotlightEnvironmentVariable)?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        switch (value.ToLowerInvariant())
        {
            case "true" or "t" or "y" or "yes" or "on" or "1":
                _options.ConfiguredEnableSpotlight ??= true;
                break;
            case "false" or "f" or "n" or "no" or "off" or "0":
                _options.ConfiguredEnableSpotlight ??= false;
                break;
            case var _ when Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme is "http" or "https":
                _options.ConfiguredEnableSpotlight ??= true;
                _options.ConfiguredSpotlightUrl ??= value;
                break;
            default:
                _options.LogWarning("Ignoring {0}, because it's neither a boolean nor a URL: {1}",
                    Constants.SpotlightEnvironmentVariable, value);
                break;
        }
    }
}
