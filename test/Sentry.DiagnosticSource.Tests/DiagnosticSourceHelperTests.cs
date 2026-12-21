using Sentry.Internal.DiagnosticSource;

namespace Sentry.DiagnosticSource.Tests;

public class DiagnosticSourceHelperTests
{
    [Fact]
    public void FilterNewLineValue_StringWithNewLine_SubStringAfterNewLine()
    {
        // Arrange
        var text = "1234\r\nSELECT *...\n FROM ...";
        var expectedText = "SELECT *...\n FROM ...";

        // Act
        var value = EFDiagnosticSourceHelper.FilterNewLineValue(text);

        // Assert
        Assert.Equal(expectedText, value);
    }

    [Fact]
    public void FilterNewLineValue_NullObject_NullString()
    {
        // Act
        var value = EFDiagnosticSourceHelper.FilterNewLineValue(null);

        // Assert
        Assert.Null(value);
    }

    [Fact]
    public void FilterNewLineValue_OneLineString_OneLineString()
    {
        // Arrange
        var text = "1234";
        var expectedText = "1234";

        // Act
        var value = EFDiagnosticSourceHelper.FilterNewLineValue(text);

        // Assert
        Assert.Equal(expectedText, value);
    }

    [Fact]
    public void FilterNewLineValue_EmptyString_EmptyString()
    {
        // Arrange
        var text = "";
        var expectedText = "";

        // Act
        var value = EFDiagnosticSourceHelper.FilterNewLineValue(text);

        // Assert
        Assert.Equal(expectedText, value);
    }

#if NET5_0_OR_GREATER
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LogTransactionSpans_DebugLevelDisabled_DoesNotAllocate(bool debug)
    {
        var hub = Substitute.For<IHub>();
        var transaction = new TransactionTracer(hub, "name", "op");
        transaction.StartChild("db.query");
        hub.SubstituteConfigureScope(new Scope { Transaction = transaction });
        var options = new SentryOptions
        {
            Debug = debug,
            DiagnosticLogger = new ConsoleDiagnosticLogger(SentryLevel.Info)
        };
        var helper = new LoggingHelper(hub, options);
        helper.LogSpans();

        var before = GC.GetAllocatedBytesForCurrentThread();
        helper.LogSpans();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    private class LoggingHelper(IHub hub, SentryOptions options) : EFDiagnosticSourceHelper(hub, options)
    {
        protected override string Operation => "db.query";

        public void LogSpans() => LogTransactionSpans();

        protected override string GetDescription(object diagnosticSourceValue) => null;

        protected override ISpan GetSpanReference(ITransactionTracer transaction, object diagnosticSourceValue) => null;

        protected override void SetSpanReference(ISpan span, object diagnosticSourceValue)
        {
        }
    }
#endif
}
