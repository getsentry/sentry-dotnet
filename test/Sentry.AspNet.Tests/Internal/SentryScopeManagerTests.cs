using Sentry.AspNet.Internal;

namespace Sentry.AspNet.Tests.Internal;

public class SentryScopeManagerTests
{
    private static SentryScopeManager GetSut() => new(
        new SentryOptions
        {
            ScopeStackContainer = new HttpContextScopeStackContainer()
        },
        Substitute.For<ISentryClient>());

    [Fact]
    public void SetScopeStack_NoHttpContext_FallbackSet()
    {
        // Arrange
        var scopeManager = GetSut();

        // Act
        scopeManager.PushScope();

        // Assert
        Assert.NotNull(scopeManager.ScopeStackContainer.Stack);
    }

    [Fact]
    public void GetScopeStack_NoHttpContext_Null()
    {
        // Arrange
        var scopeManager = GetSut();

        // Assert
        Assert.Null(scopeManager.ScopeStackContainer.Stack);
    }

    [Fact]
    public void ScopeStack_NoHttpContext_IsNotSharedBetweenThreads()
    {
        // Arrange
        var scopeManager = GetSut();
        using var barrier = new Barrier(2);
        var tags = new string[2];

        void Work(int index)
        {
            var name = $"worker-{index}";
            scopeManager.PushScope();
            scopeManager.ConfigureScope(s => s.SetTag("worker", name));
            barrier.SignalAndWait();
            tags[index] = scopeManager.GetCurrent().Key.Tags["worker"];
        }

        // Act
        var threads = new[] { new Thread(() => Work(0)), new Thread(() => Work(1)) };
        foreach (var thread in threads)
        {
            thread.Start();
        }
        foreach (var thread in threads)
        {
            thread.Join();
        }

        // Assert
        Assert.Equal("worker-0", tags[0]);
        Assert.Equal("worker-1", tags[1]);
    }
}
