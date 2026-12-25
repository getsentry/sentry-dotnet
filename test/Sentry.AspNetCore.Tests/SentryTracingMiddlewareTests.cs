#pragma warning disable CS0618

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Sentry.AspNetCore.TestUtils;
using Sentry.Internal.DataCollection;
using Sentry.Internal.OpenTelemetry;

namespace Sentry.AspNetCore.Tests;

public class SentryTracingMiddlewareTests
{
    [Fact]
    public async Task Transactions_are_grouped_by_route()
    {
        // Arrange
        var sentryClient = Substitute.For<ISentryClient>();

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes =>
                {
                    routes.Map("/person/{id}", async ctx =>
                    {
                        var id = ctx.GetRouteValue("id") as string;
                        await ctx.Response.WriteAsync($"Person #{id}");
                    });
                });
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetStringAsync("/person/13");
        await client.GetStringAsync("/person/69");

        // Assert
        sentryClient.Received(2).CaptureTransaction(
            Arg.Is<SentryTransaction>(transaction =>
                transaction.Name == "GET /person/{id}" &&
                transaction.NameSource == TransactionNameSource.Route),
            Arg.Any<Scope>(),
            Arg.Any<SentryHint>()
            );
    }

    [Fact]
    public async Task Transaction_is_bound_on_the_scope_automatically()
    {
        // Arrange
        ITransactionData transaction = null;

        var sentryClient = Substitute.For<ISentryClient>();

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1.0 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes =>
                {
                    routes.Map("/person/{id}", _ =>
                    {
                        transaction = (ITransactionData)hub.GetSpan();
                        return Task.CompletedTask;
                    });
                });
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetStringAsync("/person/13");

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be("GET /person/{id}");
        transaction.NameSource.Should().Be(TransactionNameSource.Route);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Transaction_is_started_automatically_from_incoming_trace_header(bool isSampled)
    {
        // Arrange
        var sentryClient = Substitute.For<ISentryClient>();

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", _ => Task.CompletedTask));
            }));

        var client = host.GetTestClient();

        // Act
        var sentryTraceHeader = isSampled
            ? "75302ac48a024bde9a3b3734a82e36c8-1000000000000000-1"
            : "75302ac48a024bde9a3b3734a82e36c8-1000000000000000-0";

        using var request = new HttpRequestMessage(HttpMethod.Get, "/person/13")
        {
            Headers =
            {
                {"sentry-trace", sentryTraceHeader}
            }
        };

        await client.SendAsync(request);

        // Assert
        if (isSampled)
        {
            sentryClient.Received(1).CaptureTransaction(Arg.Is<SentryTransaction>(t =>
                    t.Name == "GET /person/{id}" &&
                    t.NameSource == TransactionNameSource.Route &&
                    t.TraceId == SentryId.Parse("75302ac48a024bde9a3b3734a82e36c8") &&
                    t.ParentSpanId == SpanId.Parse("1000000000000000") &&
                    t.IsSampled == true
                ),
                Arg.Any<Scope>(),
                Arg.Any<SentryHint>()
            );
        }
        else
        {
            sentryClient.DidNotReceive().CaptureTransaction(Arg.Any<SentryTransaction>(),
                Arg.Any<Scope>(),
                Arg.Any<SentryHint>()
            );
        }
    }

    [Fact]
    public async Task Transaction_name_includes_slash_prefix()
    {
        // Arrange
        var sentryClient = Substitute.For<ISentryClient>();

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("foo", _ => Task.CompletedTask));
            }));

        var client = host.GetTestClient();
        SentryTransaction transaction = null;
        sentryClient.CaptureTransaction(
            Arg.Do<SentryTransaction>(t => transaction = t),
            Arg.Any<Scope>(),
            Arg.Any<SentryHint>()
            );

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Get, "foo");

        await client.SendAsync(request);

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be("GET /foo");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TraceID_from_trace_header_propagates_to_outbound_requests(bool shouldPropagate)
    {
        // Arrange
        var sentryClient = Substitute.For<ISentryClient>();

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1
        };

        if (!shouldPropagate)
        {
            options.TracePropagationTargets.Clear();
        }

        var hub = new Hub(options, sentryClient);

        HttpRequestHeaders outboundRequestHeaders = null;

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", async _ =>
                {
                    // simulate an outbound request and capture the request headers
                    using var innerHandler = new RecordingHttpMessageHandler(new FakeHttpMessageHandler());
                    using var sentryHandler = new SentryHttpMessageHandler(innerHandler, hub);
                    using var client = new HttpClient(sentryHandler);
                    await client.GetAsync("https://localhost/");
                    using var request = innerHandler.GetRequests().Single();
                    outboundRequestHeaders = request.Headers;
                }));
            }));

        var client = host.GetTestClient();

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Get, "/person/13")
        {
            Headers =
            {
                {"sentry-trace", "75302ac48a024bde9a3b3734a82e36c8-1000000000000000"}
            }
        };

        await client.SendAsync(request);

        // Assert
        Assert.NotNull(outboundRequestHeaders);
        if (shouldPropagate)
        {
            outboundRequestHeaders.Should().Contain(h =>
                h.Key == "sentry-trace" &&
                h.Value.First().StartsWith("75302ac48a024bde9a3b3734a82e36c8-"));
        }
        else
        {
            outboundRequestHeaders.Should().NotContain(h => h.Key == "sentry-trace");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Baggage_header_propagates_to_outbound_requests(bool shouldPropagate)
    {
        // incoming baggage header
        const string incomingBaggage =
            "sentry-trace_id=75302ac48a024bde9a3b3734a82e36c8, " +
            "sentry-public_key=d4d82fc1c2c4032a83f3a29aa3a3aff, " +
            "sentry-sample_rand=0.1234, " +
            "sentry-sample_rate=0.5, " +
            "foo-bar=abc123";

        // other baggage already on the outbound request (manually in this test, but in theory by some other middleware)
        const string existingOutboundBaggage = "other-value=abc123";

        // we expect this to be the result on outbound requests
        string expectedOutboundBaggage;
        if (shouldPropagate)
        {
            expectedOutboundBaggage =
                "other-value=abc123, " +
                "sentry-trace_id=75302ac48a024bde9a3b3734a82e36c8, " +
                "sentry-public_key=d4d82fc1c2c4032a83f3a29aa3a3aff, " +
                "sentry-sample_rand=0.1234, " +
                "sentry-sample_rate=1";
        }
        else
        {
            expectedOutboundBaggage = "other-value=abc123";
        }

        // Note that we "play nice" with existing headers on the outbound request, but we do not propagate other
        // non-Sentry headers on the inbound request.  The expectation is that the other vendor would add their
        // own middleware to do that.

        // Arrange
        var sentryClient = Substitute.For<ISentryClient>();

        var options = new SentryOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1
        };

        if (!shouldPropagate)
        {
            options.TracePropagationTargets.Clear();
        }

        var hub = new Hub(options, sentryClient);

        HttpRequestHeaders outboundRequestHeaders = null;

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", async _ =>
                {
                    // simulate an outbound request and capture the request headers
                    using var innerHandler = new RecordingHttpMessageHandler(new FakeHttpMessageHandler());
                    using var sentryHandler = new SentryHttpMessageHandler(innerHandler, hub);
                    using var client = new HttpClient(sentryHandler);
                    client.DefaultRequestHeaders.Add("baggage", existingOutboundBaggage);
                    await client.GetAsync("https://localhost/");
                    using var request = innerHandler.GetRequests().Single();
                    outboundRequestHeaders = request.Headers;
                }));
            }));

        var client = host.GetTestClient();

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Get, "/person/13")
        {
            Headers =
            {
                {"baggage", incomingBaggage}
            }
        };

        await client.SendAsync(request);

        // Assert
        Assert.NotNull(outboundRequestHeaders);
        outboundRequestHeaders.Should().Contain(h =>
            h.Key == "baggage" &&
            h.Value.First() == expectedOutboundBaggage);
    }

    [Fact]
    public async Task Baggage_header_sets_dynamic_sampling_context()
    {
        const string incomingBaggageHeader =
            "sentry-trace_id=75302ac48a024bde9a3b3734a82e36c8, " +
            "sentry-public_key=d4d82fc1c2c4032a83f3a29aa3a3aff, " +
            "sentry-sample_rand=0.1234, " +
            "sentry-sample_rate=0.5";

        const string expectedBaggageHeader =
            "sentry-trace_id=75302ac48a024bde9a3b3734a82e36c8, " +
            "sentry-public_key=d4d82fc1c2c4032a83f3a29aa3a3aff, " +
            "sentry-sample_rand=0.1234, " +
            "sentry-sample_rate=1";

        // Arrange
        TransactionTracer transaction = null;

        var sentryClient = Substitute.For<ISentryClient>();

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes =>
                {
                    routes.Map("/person/{id}", _ =>
                    {
                        transaction = (TransactionTracer)hub.GetSpan();
                        return Task.CompletedTask;
                    });
                });
            }));

        var client = host.GetTestClient();

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Get, "/person/13")
        {
            Headers =
            {
                {"baggage", incomingBaggageHeader}
            }
        };

        await client.SendAsync(request);

        // Assert
        var dsc = transaction?.DynamicSamplingContext;
        Assert.NotNull(dsc);
        Assert.Equal(expectedBaggageHeader, dsc.ToBaggageHeader().ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Transaction_cookie_attribute_is_filtered_and_gated_on_SendDefaultPii(bool sendDefaultPii)
    {
        var transaction = await GetTransactionForRequestWithCookies(options => options.SendDefaultPii = sendDefaultPii);

        transaction.Should().NotBeNull();
        if (sendDefaultPii)
        {
            var cookies = transaction.Data[CookieFilter.RequestCookieAttribute].Should().BeOfType<string[]>().Subject;
            cookies.Should().Equal("user_session=[Filtered]", "theme=dark-mode", "[Filtered]");
        }
        else
        {
            transaction.Data.Should().NotContainKey(CookieFilter.RequestCookieAttribute);
        }
    }

    [Fact]
    public async Task Transaction_cookie_attribute_follows_DataCollection_Cookies_over_SendDefaultPii()
    {
        var transaction = await GetTransactionForRequestWithCookies(options =>
        {
            options.SendDefaultPii = false;
            options.ConfigureDataCollection(dataCollection =>
                dataCollection.Cookies = KeyValueCollectionBehavior.DenyList("theme"));
        });

        transaction.Should().NotBeNull();
        var cookies = transaction.Data[CookieFilter.RequestCookieAttribute].Should().BeOfType<string[]>().Subject;
        cookies.Should().Equal("user_session=[Filtered]", "theme=[Filtered]", "[Filtered]");
    }

    [Fact]
    public async Task Transaction_cookie_attribute_not_set_when_DataCollection_Cookies_off()
    {
        var transaction = await GetTransactionForRequestWithCookies(options =>
        {
            options.SendDefaultPii = true;
            options.ConfigureDataCollection(dataCollection => dataCollection.Cookies = KeyValueCollectionBehavior.Off);
        });

        transaction.Should().NotBeNull();
        transaction.Data.Should().NotContainKey(CookieFilter.RequestCookieAttribute);
    }

    private static async Task<ITransactionData> GetTransactionForRequestWithCookies(Action<SentryAspNetCoreOptions> configureOptions)
    {
        ITransactionData transaction = null;

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 });

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry(configureOptions)
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes =>
                {
                    routes.Map("/person/{id}", _ =>
                    {
                        transaction = (ITransactionData)hub.GetSpan();
                        return Task.CompletedTask;
                    });
                });
            }));

        var client = host.GetTestClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/person/13");
        request.Headers.Add("Cookie", "user_session=abc; theme=dark-mode;opaque-token");
        await client.SendAsync(request);

        return transaction;
    }

    [Fact]
    public async Task Transaction_is_automatically_populated_with_request_data()
    {
        // Arrange
        ITransactionData transaction = null;

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 });

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes =>
                {
                    routes.Map("/person/{id}", _ =>
                    {
                        transaction = (ITransactionData)hub.GetSpan();
                        return Task.CompletedTask;
                    });
                });
            }));

        var client = host.GetTestClient();

        // Act
        using var request = new HttpRequestMessage(HttpMethod.Get, "/person/13") { Headers = { { "foo", "bar" } } };

        await client.SendAsync(request);

        // Assert
        transaction.Should().NotBeNull();
        transaction.Request.Method.Should().Be("GET");
        transaction.Request.Url.Should().Be("http://localhost/person/13");
        transaction.Request.Headers.Should().Contain(new KeyValuePair<string, string>("foo", "bar"));
        transaction.Extra.Should().ContainKey(OtelSemanticConventions.AttributeHttpRequestMethod);
        transaction.Extra[OtelSemanticConventions.AttributeHttpRequestMethod].Should().Be("GET");
        transaction.Extra.Should().ContainKey(OtelSemanticConventions.AttributeHttpResponseStatusCode);
        transaction.Extra[OtelSemanticConventions.AttributeHttpResponseStatusCode].Should().Be(200);
        transaction.Contexts.Trace.Origin.Should().Be(SentryTracingMiddleware.AspNetCoreOrigin);
    }

    [Fact]
    public async Task Transaction_sampling_context_contains_HTTP_context_data()
    {
        // Arrange
        TransactionSamplingContext samplingContext = null;
        HttpContext httpContext = null;

        var sentryClient = Substitute.For<ISentryClient>();

        var hub = new Hub(new SentryOptions
        {
            Dsn = ValidDsn,
            TracesSampler = ctx =>
            {
                samplingContext = ctx;
                return 1;
            }
        }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", context =>
                {
                    httpContext = context;
                    return Task.CompletedTask;
                }));
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetAsync("/person/13");

        // Assert
        samplingContext.Should().NotBeNull();
        samplingContext.TryGetHttpMethod().Should().Be("GET");
        samplingContext.TryGetHttpRoute().Should().Be("/person/{id}");
        samplingContext.TryGetHttpPath().Should().Be("/person/13");
        samplingContext.TryGetHttpContext().Should().BeSameAs(httpContext);
    }

    [Fact]
    public async Task Transaction_binds_exception_thrown()
    {
        // Arrange
        var sentryClient = Substitute.For<ISentryClient>();

        var hub = new Hub(new SentryOptions
        {
            Dsn = ValidDsn,
            TracesSampler = _ => 1.0
        }, sentryClient);
        var exception = new Exception();

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                // We have to do this before routing, otherwise it won't wrap our SentryTracingMiddleware, which is what
                // binds the ExceptionToSpanMap
                app.Use(async (_, c) =>
                {
                    try
                    {
                        await c().ConfigureAwait(false);
                    }
                    catch
                    {
                        // We just want to know if it got into Sentry's Hub
                    }
                });
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", _ => throw exception));
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetAsync("/person/13");

        // Assert
        Assert.True(hub.ExceptionToSpanMap.TryGetValue(exception, out var span));
        Assert.Equal(SpanStatus.InternalError, span?.Status);
    }

    [Fact]
    public async Task Unsampled_transaction_recorded_for_Spotlight_is_named_and_finished()
    {
        // Arrange
        var spotlight = new List<string>();
        var sentry = new RecordingTransport();
        using var hub = new Hub(new SentryAspNetCoreOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 0,
            EnableSpotlight = true,
            AutoSessionTracking = false,
            Transport = sentry,
            RequestBodyCompressionLevel = System.IO.Compression.CompressionLevel.NoCompression,
            CreateHttpMessageHandler = () => new CallbackHttpClientHandler(async request =>
                spotlight.Add(await request.Content!.ReadAsStringAsync()))
        });

        using var host = TestServerHost.Start(web => web
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
                services.AddRouting();
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseEndpoints(routes => routes.Map("/person/{id}", _ => Task.CompletedTask));
            }));

        // Act
        await host.GetTestClient().GetStringAsync("/person/13");
        await hub.FlushAsync(TimeSpan.FromSeconds(10));

        // Assert
        spotlight.Should().ContainSingle(e => e.Contains("\"type\":\"transaction\""))
            .Which.Should().Contain("\"transaction\":\"GET /person/{id}\"");
        sentry.Envelopes.SelectMany(e => e.Items).Should().NotContain(i => i.TryGetType() == "transaction");
    }

    [Fact]
    public async Task ExceptionThrownAsync_DoesNotCrashKestrel()
    {
        var sentryClient = Substitute.For<ISentryClient>();
        var options = new SentryAspNetCoreOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1
        };

        var hub = new Hub(options, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
                services.AddRouting();
            }).Configure(app =>
            {
                app.UseRouting();
                app.UseSentryTracing();
                app.UseEndpoints(routes =>
                {
                    routes.Map("/", _ => Task.CompletedTask);
                    routes.Map("/crash", async _ =>
                    {
                        await Task.Yield();
                        throw new Exception();
                    });
                });
            }));

        var client = host.GetTestClient();

        // Act
        try
        {
            await client.GetStringAsync("/crash");
        }
        // Expected error.
        catch
        {
            // ignored
        }

        // Assert
        // Make sure Kestrel is still alive by making another request
        var response = await client.GetAsync("/");
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
    }

    [Fact]
    public async Task Transaction_TransactionNameProviderSetSet_TransactionNameSet()
    {
        // Arrange
        SentryTransaction transaction = null;

        var expectedName = "My custom name";

        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.When(x => x.CaptureTransaction(Arg.Any<SentryTransaction>(), Arg.Any<Scope>(), Arg.Any<SentryHint>()))
            .Do(callback => transaction = callback.Arg<SentryTransaction>());
        var options = new SentryAspNetCoreOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1
        };

        var hub = new Hub(options, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseSentry(aspNewOptions => aspNewOptions.TransactionNameProvider = _ => expectedName)
            .ConfigureServices(services =>
            {
                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            }).Configure(app => app.UseSentryTracing()));

        var client = host.GetTestClient();

        // Act
        try
        {
            await client.GetStringAsync("/person/13.bmp");
        }
        // Expected error.
        catch (HttpRequestException ex) when (ex.Message.Contains("404"))
        { }

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be($"GET {expectedName}");
        transaction.NameSource.Should().Be(TransactionNameSource.Custom);
    }

    [Fact]
    public async Task Transaction_TransactionNameProviderSetUnset_TransactionNameSetToUrlPath()
    {
        // Arrange
        SentryTransaction transaction = null;

        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.When(x => x.CaptureTransaction(Arg.Any<SentryTransaction>(), Arg.Any<Scope>(), Arg.Any<SentryHint>()))
            .Do(callback => transaction = callback.Arg<SentryTransaction>());
        var options = new SentryAspNetCoreOptions
        {
            Dsn = ValidDsn,
            TracesSampleRate = 1
        };

        var hub = new Hub(options, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseSentry()
            .ConfigureServices(services =>
            {
                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            }).Configure(app => app.UseSentryTracing()));

        var client = host.GetTestClient();

        // Act
        try
        {
            await client.GetStringAsync("/person/13.bmp");
        }
        // Expected error.
        catch (HttpRequestException ex) when (ex.Message.Contains("404"))
        { }

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be("GET /person/13.bmp");
        transaction.NameSource.Should().Be(TransactionNameSource.Url);
    }

    [Fact]
    public async Task Transaction_TransactionNameProviderSetForRoutedRequest_ProviderOverridesRouteName()
    {
        // Arrange
        SentryTransaction transaction = null;

        const string expectedName = "My custom name";

        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.When(x => x.CaptureTransaction(Arg.Any<SentryTransaction>(), Arg.Any<Scope>(), Arg.Any<SentryHint>()))
            .Do(callback => transaction = callback.Arg<SentryTransaction>());

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry(aspNetOptions =>
            {
                aspNetOptions.TransactionNameProvider = _ => expectedName;
                aspNetOptions.PreferTransactionNameProvider = true;
            })
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", _ => Task.CompletedTask));
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetStringAsync("/person/13");

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be($"GET {expectedName}");
        transaction.NameSource.Should().Be(TransactionNameSource.Custom);
    }

    [Fact]
    public async Task Transaction_TransactionNameProviderSetForRoutedRequest_DefaultsToRouteBehaviour()
    {
        // Arrange
        SentryTransaction transaction = null;

        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.When(x => x.CaptureTransaction(Arg.Any<SentryTransaction>(), Arg.Any<Scope>(), Arg.Any<SentryHint>()))
            .Do(callback => transaction = callback.Arg<SentryTransaction>());

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry(aspNetOptions => aspNetOptions.TransactionNameProvider = _ => "My custom name")
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", _ => Task.CompletedTask));
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetStringAsync("/person/13");

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be("GET /person/{id}");
        transaction.NameSource.Should().Be(TransactionNameSource.Route);
    }

    [Fact]
    public async Task Transaction_PreferTransactionNameProviderWithNullReturn_PreservesRouteName()
    {
        // Arrange
        SentryTransaction transaction = null;

        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.When(x => x.CaptureTransaction(Arg.Any<SentryTransaction>(), Arg.Any<Scope>(), Arg.Any<SentryHint>()))
            .Do(callback => transaction = callback.Arg<SentryTransaction>());

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry(aspNetOptions =>
            {
                aspNetOptions.TransactionNameProvider = _ => null;
                aspNetOptions.PreferTransactionNameProvider = true;
            })
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", _ => Task.CompletedTask));
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetStringAsync("/person/13");

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be("GET /person/{id}");
        transaction.NameSource.Should().Be(TransactionNameSource.Route);
    }

    [Fact]
    public async Task Transaction_TransactionNameProviderThrows_UsesUnlabeledTransactionName()
    {
        // Arrange
        SentryTransaction transaction = null;

        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.When(x => x.CaptureTransaction(Arg.Any<SentryTransaction>(), Arg.Any<Scope>(), Arg.Any<SentryHint>()))
            .Do(callback => transaction = callback.Arg<SentryTransaction>());

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseSentry(aspNetOptions => aspNetOptions.TransactionNameProvider = _ => throw new InvalidOperationException())
            .ConfigureServices(services =>
            {
                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseSentryTracing();
                app.Run(_ => Task.CompletedTask);
            }));

        var client = host.GetTestClient();

        // Act
        var response = await client.GetAsync("/person/13");

        // Assert
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be("<unlabeled transaction>");
        transaction.NameSource.Should().Be(TransactionNameSource.Custom);
    }

    [Fact]
    public async Task Transaction_PreferTransactionNameProviderThrows_PreservesRouteName()
    {
        // Arrange
        SentryTransaction transaction = null;

        var sentryClient = Substitute.For<ISentryClient>();
        sentryClient.When(x => x.CaptureTransaction(Arg.Any<SentryTransaction>(), Arg.Any<Scope>(), Arg.Any<SentryHint>()))
            .Do(callback => transaction = callback.Arg<SentryTransaction>());

        var hub = new Hub(new SentryOptions { Dsn = ValidDsn, TracesSampleRate = 1 }, sentryClient);

        using var host = TestServerHost.Start(web => web
            .UseDefaultServiceProvider(di => di.EnableValidation())
            .UseSentry(aspNetOptions =>
            {
                aspNetOptions.TransactionNameProvider = _ => throw new InvalidOperationException();
                aspNetOptions.PreferTransactionNameProvider = true;
            })
            .ConfigureServices(services =>
            {
                services.AddRouting();

                services.RemoveAll(typeof(Func<IHub>));
                services.AddSingleton<Func<IHub>>(() => hub);
            })
            .Configure(app =>
            {
                app.UseRouting();

                app.UseEndpoints(routes => routes.Map("/person/{id}", _ => Task.CompletedTask));
            }));

        var client = host.GetTestClient();

        // Act
        await client.GetStringAsync("/person/13");

        // Assert
        transaction.Should().NotBeNull();
        transaction.Name.Should().Be("GET /person/{id}");
        transaction.NameSource.Should().Be(TransactionNameSource.Route);
    }
}
