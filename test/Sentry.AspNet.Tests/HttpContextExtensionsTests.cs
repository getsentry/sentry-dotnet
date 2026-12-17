#pragma warning disable CS0618

using Sentry.Internal.DataCollection;
using Sentry.Internal.OpenTelemetry;
using HttpCookie = System.Web.HttpCookie;

namespace Sentry.AspNet.Tests;

public class HttpContextExtensionsTests
{
    [Fact]
    public void StartSentryTransaction_CreatesValidTransaction()
    {
        // Arrange
        using var _ = SentrySdk.UseHub(new Hub(
            new SentryOptions
            {
                Dsn = ValidDsn,
                TracesSampleRate = 1.0
            },
            Substitute.For<ISentryClient>()
        ));

        var context = HttpContextBuilder.Build();

        // Act
        var transaction = context.StartSentryTransaction();

        // Assert
        transaction.Name.Should().Be("GET /the/path");
        transaction.Operation.Should().Be("http.server");
        transaction.NameSource.Should().Be(TransactionNameSource.Url);
        transaction.Contexts.Trace.Origin.Should().Be(HttpContextExtensions.AspNetOrigin);
    }

    [Fact]
    public void StartSentryTransaction_BindsToScope()
    {
        // Arrange
        using var _ = SentrySdk.UseHub(new Hub(
            new SentryOptions
            {
                Dsn = ValidDsn
            },
            Substitute.For<ISentryClient>()
        ));

        var context = HttpContextBuilder.Build();

        // Act
        var transaction = context.StartSentryTransaction();
        var transactionFromScope = SentrySdk.GetSpan();

        // Assert
        transactionFromScope.Should().BeSameAs(transaction);
    }

    [Fact]
    public void FinishSentryTransaction_FinishesTransaction()
    {
        // Arrange
        using var _ = SentrySdk.UseHub(new Hub(
            new SentryOptions
            {
                Dsn = ValidDsn,
                TracesSampleRate = 1.0
            },
            Substitute.For<ISentryClient>()
        ));

        var context = HttpContextBuilder.Build(404);

        // Act
        var transaction = context.StartSentryTransaction();
        context.FinishSentryTransaction();

        // Assert
        transaction.IsFinished.Should().BeTrue();
        transaction.Status.Should().Be(SpanStatus.NotFound);
        transaction.Data.Should().Contain(OtelSemanticConventions.AttributeHttpResponseStatusCode, 404);
    }

    [Fact]
    public void FinishSentryTransaction_ErrorWithRedirect_FinishesWithErrorStatus()
    {
        // Arrange
        using var _ = SentrySdk.UseHub(new Hub(
            new SentryOptions
            {
                Dsn = ValidDsn,
                TracesSampleRate = 1.0
            },
            Substitute.For<ISentryClient>()
        ));

        var context = HttpContextBuilder.Build(302);
        context.AddError(new Exception());

        // Act
        var transaction = context.StartSentryTransaction();
        context.FinishSentryTransaction();

        // Assert
        transaction.Status.Should().Be(SpanStatus.InternalError);
    }

    [Fact]
    public void FinishSentryTransaction_HttpExceptionWithRedirect_FinishesWithItsStatus()
    {
        // Arrange
        using var _ = SentrySdk.UseHub(new Hub(
            new SentryOptions
            {
                Dsn = ValidDsn,
                TracesSampleRate = 1.0
            },
            Substitute.For<ISentryClient>()
        ));

        var context = HttpContextBuilder.Build(302);
        context.AddError(new HttpException(404, "Not Found"));

        // Act
        var transaction = context.StartSentryTransaction();
        context.FinishSentryTransaction();

        // Assert
        transaction.Status.Should().Be(SpanStatus.NotFound);
    }

    [Fact]
    public void StartSentryTransaction_SendDefaultPii_set_to_true_filters_cookies()
    {
        // Arrange
        using var _ = SentrySdk.UseHub(new Hub(
            new SentryOptions
            {
                Dsn = ValidDsn,
                TracesSampleRate = 1.0,
                SendDefaultPii = true
            },
            Substitute.For<ISentryClient>()
        ));
        var context = HttpContextBuilder.BuildWithCookies(new[]
        {
            new HttpCookie("user_session", "abc"),
            new HttpCookie("theme", "dark-mode")
        });

        // Act
        var transaction = context.StartSentryTransaction();

        // Assert
        transaction.Request.Cookies.Should().Be("user_session=[Filtered]; theme=dark-mode");
        var attribute = transaction.Data[CookieFilter.RequestCookieAttribute].Should().BeOfType<string[]>().Subject;
        attribute.Should().Equal("user_session=[Filtered]", "theme=dark-mode");
    }

    [Fact]
    public void StartSentryTransaction_SendDefaultPii_set_to_true_does_not_set_cookies_if_none_found()
    {
        // Arrange
        using var _ = SentrySdk.UseHub(new Hub(
            new SentryOptions
            {
                Dsn = ValidDsn,
                TracesSampleRate = 1.0,
                SendDefaultPii = true
            },
            Substitute.For<ISentryClient>()
        ));
        var context = HttpContextBuilder.BuildWithCookies(new HttpCookie[] { });

        // Act
        var transaction = context.StartSentryTransaction();

        // Assert
        transaction.Request.Cookies.Should().BeEmpty();
    }

    [Fact]
    public void StartSentryTransaction_SendDefaultPii_set_to_false_does_not_set_cookies()
    {
        // Arrange
        var context = HttpContextBuilder.BuildWithCookies(new[] { new HttpCookie("foo", "bar") });

        SentryClientExtensions.SentryOptionsForTestingOnly = new SentryOptions
        {
            SendDefaultPii = false
        };

        // Act
        var transaction = context.StartSentryTransaction();

        // Assert
        transaction.Request.Cookies.Should().BeNull();
    }

    [Fact]
    public void StartSentryTransaction_DataCollectionCookiesOff_DoesNotSetCookies()
    {
        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1.0,
            SendDefaultPii = true
        };
        options.ConfigureDataCollection(dataCollection => dataCollection.Cookies = KeyValueCollectionBehavior.Off);
        using var _ = SentrySdk.UseHub(new Hub(options, Substitute.For<ISentryClient>()));
        var context = HttpContextBuilder.BuildWithCookies(new[] { new HttpCookie("theme", "dark-mode") });

        var transaction = context.StartSentryTransaction();

        transaction.Request.Cookies.Should().BeNull();
        transaction.Data.Should().NotContainKey(CookieFilter.RequestCookieAttribute);
    }

    [Fact]
    public void StartSentryTransaction_DataCollectionCookiesDenyList_FiltersCookiesWithoutSendDefaultPii()
    {
        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1.0,
            SendDefaultPii = false
        };
        options.ConfigureDataCollection();
        using var _ = SentrySdk.UseHub(new Hub(options, Substitute.For<ISentryClient>()));
        var context = HttpContextBuilder.BuildWithCookies(new[]
        {
            new HttpCookie("user_session", "abc"),
            new HttpCookie("theme", "dark-mode")
        });

        var transaction = context.StartSentryTransaction();

        transaction.Request.Cookies.Should().Be("user_session=[Filtered]; theme=dark-mode");
    }

    [Fact]
    public void StartSentryTransaction_missing_options_does_not_set_cookies()
    {
        // Arrange
        var context = HttpContextBuilder.BuildWithCookies(new[] { new HttpCookie("foo", "bar") });

        // Act
        var transaction = context.StartSentryTransaction();

        // Assert
        transaction.Request.Cookies.Should().BeNull();
    }
}
