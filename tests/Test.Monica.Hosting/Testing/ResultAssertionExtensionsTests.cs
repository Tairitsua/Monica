using AwesomeAssertions;
using Monica.Core.Results;
using Monica.Testing.Results;
using Xunit;

namespace Test.Monica.Hosting.Testing;

public sealed class ResultAssertionExtensionsTests
{
    [Fact]
    public void ShouldSucceed_ShouldReturnResultOrPayloadWhenSuccessful()
    {
        var nonGeneric = Result.Success();
        nonGeneric.Message = "done";
        nonGeneric.ShouldSucceed("done").Should().BeSameAs(nonGeneric);

        var generic = Result.Success(42);
        generic.Message = "loaded";
        generic.ShouldSucceed("loaded").Should().Be(42);
    }

    [Fact]
    public void ShouldSucceed_WhenFailed_ShouldThrowXunitAssertionException()
    {
        var failed = Result.Failure("boom", ResultStatus.Conflict);

        var exception = Assert.Throws<ResultAssertionException>(() => { _ = failed.ShouldSucceed(); });

        exception.Message.Should().Contain(nameof(ResultStatus.Conflict)).And.Contain("boom");
        exception.GetType().GetInterfaces().Should().Contain(i => i.Name == "IAssertionException");
    }

    [Fact]
    public void ShouldFail_ShouldValidateStatusAndMessage()
    {
        var failed = Result.Failure("missing", ResultStatus.NotFound);
        failed.ShouldFail(ResultStatus.NotFound, "missing").Should().BeSameAs(failed);

        var genericFailed = Result.Failure<int>("bad", ResultStatus.BadRequest);
        genericFailed.ShouldFail(ResultStatus.BadRequest, "bad").Should().BeSameAs(genericFailed);

        Assert.Throws<ResultAssertionException>(() => { _ = failed.ShouldFail(ResultStatus.BadRequest); });
        Assert.Throws<ResultAssertionException>(() => { _ = failed.ShouldFail(ResultStatus.NotFound, "other"); });
    }

    [Fact]
    public void MonicaTestingAssembly_ShouldNotReferenceAwesomeAssertions()
    {
        var testingRefs = typeof(ResultAssertionExtensions).Assembly.GetReferencedAssemblies()
            .Select(name => name.Name);
        testingRefs.Should().NotContain("AwesomeAssertions");
    }
}
