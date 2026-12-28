using Sentry.Protocol.Envelopes;

namespace Sentry.Internal.Http;

internal class RateLimitCategory : IEquatable<RateLimitCategory>
{
    public string Name { get; }

    public bool IsMatchAll => string.IsNullOrWhiteSpace(Name);

    public RateLimitCategory(string name) => Name = name;

    public bool Matches(EnvelopeItem item) =>
        // Rate limits are keyed by data category (e.g. "error", "monitor", "metric_bucket"), not envelope item type.
        IsMatchAll || Matches(item.DataCategory) || (item.ByteDataCategory is { } byteCategory && Matches(byteCategory));

    private bool Matches(DataCategory category) =>
        string.Equals(Name, category.ToString(), StringComparison.OrdinalIgnoreCase);

    public bool Equals(RateLimitCategory? other)
    {
        if (ReferenceEquals(null, other))
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object? obj)
    {
        if (ReferenceEquals(null, obj))
        {
            return false;
        }

        if (ReferenceEquals(this, obj))
        {
            return true;
        }

        if (obj.GetType() != GetType())
        {
            return false;
        }

        return Equals((RateLimitCategory)obj);
    }

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Name);
}
