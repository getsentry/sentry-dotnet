#pragma warning disable CS0618

namespace Sentry.Tests;

public class SentryHttpFailedRequestHandlerTests
{
    private readonly IHub _hub;

    public SentryHttpFailedRequestHandlerTests()
    {
        _hub = Substitute.For<IHub>();
    }

    private SentryHttpFailedRequestHandler GetSut(SentryOptions options)
    {
        return new SentryHttpFailedRequestHandler(_hub, options);
    }

    private static HttpResponseMessage ForbiddenResponse()
        => new(HttpStatusCode.Forbidden);

    private static HttpResponseMessage InternalServerErrorResponse()
        => new(HttpStatusCode.InternalServerError);

    private SentryEvent CaptureEvent(SentryOptions options, HttpResponseMessage response)
    {
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        GetSut(options).HandleResponse(response);
        return @event;
    }

    [Fact]
    public void HandleResponse_Disabled_DontCapture()
    {
        // Arrange
        var sut = GetSut(new SentryOptions
        {
            CaptureFailedRequests = false
        });

        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage();

        // Act
        sut.HandleResponse(response);

        // Assert
        _hub.DidNotReceiveWithAnyArgs().CaptureEvent(null!);
    }

    [Theory]
    [InlineData(100)] // Continue
    [InlineData(101)] // Switching Protocols
    [InlineData(199)] // Edge of informational range
    [InlineData(200)] // OK
    [InlineData(201)] // Created
    [InlineData(299)] // Edge of success range
    [InlineData(300)] // Multiple Choices
    [InlineData(301)] // Moved Permanently
    [InlineData(399)] // Edge of redirect range
    [InlineData(400)] // Bad Request
    [InlineData(401)] // Unauthorized
    [InlineData(403)] // Forbidden
    [InlineData(404)] // Not Found
    [InlineData(499)] // Edge of client error range
    [InlineData(600)] // Beyond default range
    public void HandleResponse_EnabledButNotInDefaultRange_DontCapture(int statusCode)
    {
        // Arrange
        var sut = GetSut(new SentryOptions
        {
            CaptureFailedRequests = true
        });

        var response = new HttpResponseMessage((HttpStatusCode)statusCode);
        response.RequestMessage = new HttpRequestMessage();

        // Act
        sut?.HandleResponse(response);

        // Assert
        _hub?.DidNotReceiveWithAnyArgs().CaptureEvent(null!);
    }

    [Theory]
    [InlineData(400)] // Bad Request - in range
    [InlineData(401)] // Unauthorized - in range
    [InlineData(404)] // Not Found - in range
    [InlineData(499)] // Edge of range
    public void HandleResponse_CustomRangeInRange_DoCapture(int statusCode)
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true,
            FailedRequestStatusCodes = new List<HttpStatusCodeRange> { (400, 499) }
        };
        var sut = GetSut(options);

        var response = new HttpResponseMessage((HttpStatusCode)statusCode);
        response.RequestMessage = new HttpRequestMessage();

        // Act
        sut.HandleResponse(response);

        // Assert
        _hub.ReceivedWithAnyArgs(1).CaptureEvent(null!);
    }

    [Theory]
    [InlineData(200)] // OK - below range
    [InlineData(399)] // Edge below range
    [InlineData(500)] // Internal Server Error - above range
    [InlineData(503)] // Service Unavailable - above range
    public void HandleResponse_CustomRangeOutOfRange_DontCapture(int statusCode)
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true,
            FailedRequestStatusCodes = new List<HttpStatusCodeRange> { (400, 499) }
        };
        var sut = GetSut(options);

        var response = new HttpResponseMessage((HttpStatusCode)statusCode);
        response.RequestMessage = new HttpRequestMessage();

        // Act
        sut.HandleResponse(response);

        // Assert
        _hub.DidNotReceiveWithAnyArgs().CaptureEvent(null!);
    }

    [Theory]
    [InlineData(200)] // OK
    [InlineData(201)] // Created
    [InlineData(204)] // No Content
    [InlineData(299)] // Edge of success range
    public void HandleResponse_RangeIncludesSuccess_DontCapture(int statusCode)
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true,
            // Misconfigured to include success codes - they should still not be captured
            FailedRequestStatusCodes = new List<HttpStatusCodeRange> { (200, 599) }
        };
        var sut = GetSut(options);

        var response = new HttpResponseMessage((HttpStatusCode)statusCode);
        response.RequestMessage = new HttpRequestMessage();

        // Act
        sut.HandleResponse(response);

        // Assert
        // Success codes should never be captured, even if in configured range
        _hub.DidNotReceiveWithAnyArgs().CaptureEvent(null!);
    }

    [Fact]
    public void HandleResponse_RequestsToSentryDsn_DontCapture()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true,
            Dsn = ValidDsn
        };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, options.Dsn);

        // Act
        sut.HandleResponse(response);

        // Assert
        _hub.DidNotReceiveWithAnyArgs().CaptureEvent(null!);
    }

    [Fact]
    public void HandleResponse_NoMatchingFailedRequestTarget_DontCapture()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true,
            FailedRequestTargets = new List<StringOrRegex> { "http://foo/" }
        };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://bar/");

        // Act
        sut.HandleResponse(response);

        // Assert
        _hub.DidNotReceiveWithAnyArgs().CaptureEvent(null!);
    }

    [Theory]
    [InlineData(500)] // Internal Server Error - in range
    [InlineData(503)] // Service Unavailable - in range
    [InlineData(599)] // Edge of range
    public void HandleResponse_FailedRequestInDefaultRange_DoCapture(int statusCode)
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true
        };
        var sut = GetSut(options);

        var response = new HttpResponseMessage((HttpStatusCode)statusCode);
        response.RequestMessage = new HttpRequestMessage();

        // Act
        sut.HandleResponse(response);

        // Assert
        _hub.ReceivedWithAnyArgs(1).CaptureEvent(null!);
    }

    [Fact]
    public void HandleResponse_FailedRequest_HasSanitizedUrl()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true
        };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse();
        var requestUri = new Uri("http://admin:1234@localhost/test/path?query=string#fragment");
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, requestUri);

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        @event.Request.Url.Should().Be("http://localhost/test/path?query=string"); // No admin:1234
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, false, "fragment")]
    [InlineData(false, true, "fragment")]
    [InlineData(true, true, "fragment")]
    public void HandleResponse_UrlWithCredentials_AlwaysStripsCredentialsAndSeparatesFragment(bool sendDefaultPii, bool configureDataCollection, string expectedFragment)
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = sendDefaultPii };
        if (configureDataCollection)
        {
            options.ConfigureDataCollection(_ => { });
        }
        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("http://admin:1234@localhost/test/path?query=string#fragment"));

        var @event = CaptureEvent(options, response);

        using (new AssertionScope())
        {
            @event.Request.Url.Should().Be("http://localhost/test/path?query=string");
            @event.Request.QueryString.Should().Be("?query=string");
            @event.Request.Fragment.Should().Be(expectedFragment);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleResponse_SensitiveQueryParameter_FiltersUrlAndQueryString(bool sendDefaultPii)
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = sendDefaultPii };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("https://example.com/api/users?token=abc123&q=a%20b%26c&page=5"));

        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        @event.Request.Url.Should().Be("https://example.com/api/users?token=[Filtered]&q=a%20b%26c&page=5");
        @event.Request.QueryString.Should().Be("?token=[Filtered]&q=a%20b%26c&page=5");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleResponse_UrlQueryParamsOff_DropsQueryAndFragment(bool sendDefaultPii)
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = sendDefaultPii };
        options.ConfigureDataCollection(dataCollection => dataCollection.UrlQueryParams = KeyValueCollectionBehavior.Off);
        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("https://example.com/api/users?q=abc&page=5#top"));

        var @event = CaptureEvent(options, response);

        using (new AssertionScope())
        {
            @event.Request.Url.Should().Be("https://example.com/api/users");
            @event.Request.QueryString.Should().BeNull();
            @event.Request.Fragment.Should().BeNull();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleResponse_SensitiveFragmentParameter_FiltersFragment(bool configureDataCollection)
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = true };
        if (configureDataCollection)
        {
            options.ConfigureDataCollection(_ => { });
        }
        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("https://example.com/callback#access_token=abc123&state=xyz"));

        var @event = CaptureEvent(options, response);

        @event.Request.Fragment.Should().Be("access_token=[Filtered]&state=xyz");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleResponse_UrlQueryParamsAllowList_FiltersOtherValues(bool sendDefaultPii)
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = sendDefaultPii };
        options.ConfigureDataCollection(dataCollection =>
            dataCollection.UrlQueryParams = KeyValueCollectionBehavior.AllowList("page", "token"));
        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, new Uri("https://example.com/api/users?token=abc&q=abc&page=5#page=6&tab=bio"));

        var @event = CaptureEvent(options, response);

        using (new AssertionScope())
        {
            @event.Request.Url.Should().Be("https://example.com/api/users?token=[Filtered]&q=[Filtered]&page=5");
            @event.Request.QueryString.Should().Be("?token=[Filtered]&q=[Filtered]&page=5");
            @event.Request.Fragment.Should().Be("page=6&tab=[Filtered]");
        }
    }

    [Fact]
    public void HandleResponse_FailedRequest_HasRequestAndResponse()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true,
            SendDefaultPii = true
        };

        var sut = GetSut(options);

        var url = "http://foo/bar/hello";
        var queryString = "?myQuery=myValue";
        var fragment = "myFragment";
        var absoluteUri = $"{url}{queryString}#{fragment}";
        var response = InternalServerErrorResponse(); // This is in the range
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, absoluteUri);
        response.Headers.Add("myHeader", "myValue");
        response.Content = new StringContent("Something broke!", Encoding.UTF8, "text/plain");

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        using (new AssertionScope())
        {
            @event.Should().NotBeNull();

            // Ensure the mechanism is set
            @event.Exception?.Data[Mechanism.MechanismKey].Should().Be(SentryHttpFailedRequestHandler.MechanismType);

            // Ensure the request properties are captured
            @event.Request.Method.Should().Be(HttpMethod.Post.ToString());
            @event.Request.Url.Should().Be($"{url}{queryString}");
            @event.Request.QueryString.Should().Be(queryString);
            @event.Request.Fragment.Should().Be(fragment);

            // Ensure the response context is captured
            @event.Contexts.Should().Contain(x => x.Key == Response.Type && x.Value is Response);

            var responseContext = @event.Contexts[Response.Type] as Response;
            responseContext?.StatusCode.Should().Be((short)response.StatusCode);
            responseContext?.BodySize.Should().Be(response.Content.Headers.ContentLength);

            @event.Contexts.Response.Headers.Should().ContainKey("myHeader");
            @event.Contexts.Response.Headers.Should().ContainValue("myValue");
        }
    }

    [Fact]
    public void HandleResponse_FailedRequestWithPii_FiltersCookies()
    {
        // Arrange
        var sut = GetSut(new SentryOptions
        {
            CaptureFailedRequests = true,
            SendDefaultPii = true
        });

        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, "http://foo/bar");
        response.RequestMessage.Headers.Add("Cookie", "user_session=abc; theme=dark-mode;opaque-token");
        response.Headers.Add("Set-Cookie", ["csrf_token=abc; Path=/; HttpOnly", "lang=en; Max-Age=3600", "opaque-token; Secure"]);

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        @event.Request.Cookies.Should().Be("user_session=[Filtered]; theme=dark-mode; [Filtered]");
        @event.Contexts.Response.Cookies.Should().Be("csrf_token=[Filtered]; lang=en; [Filtered]");
    }

    [Fact]
    public void HandleResponse_FailedRequestNoPii_SkipsCookies()
    {
        var response = ResponseWithCookies();

        var @event = CaptureEvent(new SentryOptions { CaptureFailedRequests = true }, response);

        using (new AssertionScope())
        {
            @event.Request.Cookies.Should().BeNull();
            @event.Contexts.Response.Cookies.Should().BeNull();
        }
    }

    [Fact]
    public void HandleResponse_ResponseCookieHeader_IsNotCollectedAsResponseCookies()
    {
        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://foo/bar");
        response.Headers.Add("Cookie", "lang=en");

        var @event = CaptureEvent(new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = true }, response);

        @event.Contexts.Response.Cookies.Should().BeNull();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleResponse_CookiesConfigured_IgnoresSendDefaultPii(bool sendDefaultPii)
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = sendDefaultPii };
        options.ConfigureDataCollection(dataCollection =>
            dataCollection.Cookies = sendDefaultPii ? KeyValueCollectionBehavior.Off : KeyValueCollectionBehavior.DenyList("theme"));

        var @event = CaptureEvent(options, ResponseWithCookies());

        using (new AssertionScope())
        {
            if (sendDefaultPii)
            {
                @event.Request.Cookies.Should().BeNull();
                @event.Contexts.Response.Cookies.Should().BeNull();
            }
            else
            {
                @event.Request.Cookies.Should().Be("user_session=[Filtered]; theme=[Filtered]");
                @event.Contexts.Response.Cookies.Should().Be("theme=[Filtered]; lang=en");
            }
        }
    }

    [Fact]
    public void HandleResponse_CookiesAllowList_KeepsOnlyMatchingValues()
    {
        var options = new SentryOptions { CaptureFailedRequests = true };
        options.ConfigureDataCollection(dataCollection => dataCollection.Cookies = KeyValueCollectionBehavior.AllowList("theme"));

        var @event = CaptureEvent(options, ResponseWithCookies());

        using (new AssertionScope())
        {
            @event.Request.Cookies.Should().Be("user_session=[Filtered]; theme=dark-mode");
            @event.Contexts.Response.Cookies.Should().Be("theme=light-mode; lang=[Filtered]");
        }
    }

    private static HttpResponseMessage ResponseWithCookies()
    {
        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://foo/bar");
        response.RequestMessage.Headers.Add("Cookie", "user_session=abc; theme=dark-mode");
        response.Headers.Add("Set-Cookie", ["theme=light-mode; Path=/", "lang=en; HttpOnly"]);
        return response;
    }

    [Fact]
    public void HandleResponse_FailedRequestNoPii_SkipsCookiesAndHeaders()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true,
            SendDefaultPii = false
        };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse(); // This is in the range
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, "http://foo/bar");
        response.Headers.Add("myHeader", "myValue");
        response.Content = new StringContent("Something broke!", Encoding.UTF8, "text/plain");
        response.Headers.Add("Cookie", "myCookie=myValue");

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        using (new AssertionScope())
        {
            @event.Should().NotBeNull();

            // Cookies and headers are not captured
            @event.Contexts.Response.Headers.Should().BeNullOrEmpty();
            @event.Contexts.Response.Cookies.Should().BeNullOrEmpty();
        }
    }

    [Fact]
    public void HandleResponse_FailedRequestWithPii_FiltersSensitiveHeaderValues()
    {
        // Arrange
        var sut = GetSut(new SentryOptions
        {
            CaptureFailedRequests = true,
            SendDefaultPii = true
        });
        var response = ResponseWithSensitiveHeaders();

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        using (new AssertionScope())
        {
            @event.Request.Headers.Should().Equal(new Dictionary<string, string>
            {
                { "Authorization", "[Filtered]" },
                { "X-Api-Key", "[Filtered]" },
                { "Cookie", "[Filtered]" },
                { "Accept", "text/plain" }
            });
            @event.Contexts.Response.Headers.Should().Equal(new Dictionary<string, string>
            {
                { "Set-Cookie", "[Filtered]" },
                { "X-Auth-Token", "[Filtered]" },
                { "myHeader", "myValue" }
            });
        }
    }

    [Fact]
    public void HandleResponse_FailedRequestNoPii_DoesNotCaptureSensitiveHeaders()
    {
        // Arrange
        var sut = GetSut(new SentryOptions
        {
            CaptureFailedRequests = true,
            SendDefaultPii = false
        });
        var response = ResponseWithSensitiveHeaders();

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        using (new AssertionScope())
        {
            @event.Request.Headers.Should().BeEmpty();
            @event.Contexts.Response.Headers.Should().BeEmpty();
        }
    }

    [Fact]
    public void HandleResponse_HeadersConfiguredWithoutSendDefaultPii_CollectsHeaders()
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = false };
        options.ConfigureDataCollection(_ => { });

        var @event = CaptureEvent(options, ResponseWithSensitiveHeaders());

        using (new AssertionScope())
        {
            @event.Request.Headers.Should().Equal(new Dictionary<string, string>
            {
                { "Authorization", "[Filtered]" },
                { "X-Api-Key", "[Filtered]" },
                { "Cookie", "[Filtered]" },
                { "Accept", "text/plain" }
            });
            @event.Contexts.Response.Headers.Should().Equal(new Dictionary<string, string>
            {
                { "Set-Cookie", "[Filtered]" },
                { "X-Auth-Token", "[Filtered]" },
                { "myHeader", "myValue" }
            });
        }
    }

    [Fact]
    public void HandleResponse_HeadersOffWithSendDefaultPii_SkipsHeaders()
    {
        var options = new SentryOptions { CaptureFailedRequests = true, SendDefaultPii = true };
        options.ConfigureDataCollection(dataCollection =>
        {
            dataCollection.HttpHeaders.Request = KeyValueCollectionBehavior.Off;
            dataCollection.HttpHeaders.Response = KeyValueCollectionBehavior.Off;
        });

        var @event = CaptureEvent(options, ResponseWithSensitiveHeaders());

        using (new AssertionScope())
        {
            @event.Request.Headers.Should().BeEmpty();
            @event.Contexts.Response.Headers.Should().BeEmpty();
        }
    }

    [Fact]
    public void HandleResponse_HeadersAllowList_KeepsOnlyMatchingNonSensitiveValues()
    {
        var options = new SentryOptions { CaptureFailedRequests = true };
        options.ConfigureDataCollection(dataCollection =>
        {
            dataCollection.HttpHeaders.Request = KeyValueCollectionBehavior.AllowList("authorization");
            dataCollection.HttpHeaders.Response = KeyValueCollectionBehavior.AllowList("myheader");
        });

        var response = ResponseWithSensitiveHeaders();
        response.Headers.Add("X-Request-ID", "abc");

        var @event = CaptureEvent(options, response);

        using (new AssertionScope())
        {
            @event.Request.Headers.Should().Equal(new Dictionary<string, string>
            {
                { "Authorization", "[Filtered]" },
                { "X-Api-Key", "[Filtered]" },
                { "Cookie", "[Filtered]" },
                { "Accept", "[Filtered]" }
            });
            @event.Contexts.Response.Headers.Should().Equal(new Dictionary<string, string>
            {
                { "Set-Cookie", "[Filtered]" },
                { "X-Auth-Token", "[Filtered]" },
                { "myHeader", "myValue" },
                { "X-Request-ID", "[Filtered]" }
            });
        }
    }

    private static HttpResponseMessage ResponseWithSensitiveHeaders()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "http://foo/bar");
        request.Headers.Add("Authorization", "Bearer secret");
        request.Headers.Add("X-Api-Key", "secret");
        request.Headers.Add("Cookie", "name=secret");
        request.Headers.Add("Accept", "text/plain");

        var response = InternalServerErrorResponse();
        response.RequestMessage = request;
        response.Headers.Add("Set-Cookie", ["first=secret", "second=secret"]);
        response.Headers.Add("X-Auth-Token", "secret");
        response.Headers.Add("myHeader", "myValue");
        return response;
    }

    [Fact]
    public void HandleResponse_FailedRequestWithHint_HasHint()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true
        };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse(); // This is in the range
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, "http://foo/bar");

        // Act
        SentryHint hint = null;
        _hub.CaptureEvent(Arg.Any<SentryEvent>(), hint: Arg.Do<SentryHint>(h => hint = h));
        sut.HandleResponse(response);

        // Assert
        using (new AssertionScope())
        {
            hint.Should().NotBeNull();

            // Response should be captured
            hint.Items[HintTypes.HttpResponseMessage].Should().Be(response);
        }
    }

    [Fact]
    public void HandleResponse_FailedRequest_HasExceptionWithStackTrace()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true
        };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://example.com/api/test");

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        using (new AssertionScope())
        {
            @event.Should().NotBeNull();
            @event.Exception.Should().NotBeNull();
            @event.Exception!.StackTrace.Should().NotBeNullOrWhiteSpace();
        }
    }

#if NET5_0_OR_GREATER // This test is only valid on .NET 5+ where we can use SetCurrentStackTrace
    [Fact]
    public void HandleResponse_FailedRequest_ExceptionStackTraceHasCallerContext()
    {
        // Arrange
        var options = new SentryOptions
        {
            CaptureFailedRequests = true
        };
        var sut = GetSut(options);

        var response = InternalServerErrorResponse();
        response.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "http://example.com/api/test");

        // Act
        SentryEvent @event = null;
        _hub.CaptureEvent(Arg.Do<SentryEvent>(e => @event = e), hint: Arg.Any<SentryHint>());
        sut.HandleResponse(response);

        // Assert
        using (new AssertionScope())
        {
            @event.Should().NotBeNull();
            @event.Exception.Should().NotBeNull();

            // Stack trace should include this test method name, proving we captured caller context on .NET 5+
            @event.Exception!.StackTrace.Should().Contain(nameof(HandleResponse_FailedRequest_ExceptionStackTraceHasCallerContext));
        }
    }
#endif
}
