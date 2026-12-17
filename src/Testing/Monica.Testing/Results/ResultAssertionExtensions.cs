using Monica.Core.Results;

namespace Monica.Testing.Results;

/// <summary>
/// Marker recognized by xUnit v3 by name to classify thrown failures as assertion failures without requiring <c>xunit.v3.assert</c>.
/// </summary>
internal interface IAssertionException;

/// <summary>
/// Exception thrown when a Monica <see cref="Result"/> assertion fails.
/// </summary>
public sealed class ResultAssertionException(string message) : Exception(message), IAssertionException;

/// <summary>
/// Provides Monica-specific result assertions for infrastructure and application tests.
/// </summary>
public static class ResultAssertionExtensions
{
    /// <summary>
    /// Asserts that the result succeeded and optionally verifies the message.
    /// </summary>
    public static Result ShouldSucceed(this Result result, string? expectedMessage = null)
    {
        if (!result.IsSuccess())
        {
            throw new ResultAssertionException(
                $"Expected result to succeed, but got status {result.Status} with message \"{result.Message}\".");
        }

        AssertExpectedMessage(result.Message, expectedMessage);
        return result;
    }

    /// <summary>
    /// Asserts that the result failed and optionally verifies the status and message.
    /// </summary>
    public static Result ShouldFail(
        this Result result,
        ResultStatus expectedStatus = ResultStatus.BadRequest,
        string? expectedMessage = null)
    {
        if (result.Status != expectedStatus)
        {
            throw new ResultAssertionException(
                $"Expected result status {expectedStatus}, but got {result.Status} with message \"{result.Message}\".");
        }

        AssertExpectedMessage(result.Message, expectedMessage);
        return result;
    }

    /// <summary>
    /// Asserts that the result succeeded and returns the payload for additional checks.
    /// </summary>
    public static T? ShouldSucceed<T>(this Result<T> result, string? expectedMessage = null)
    {
        if (!result.IsSuccess())
        {
            throw new ResultAssertionException(
                $"Expected result to succeed, but got status {result.Status} with message \"{result.Message}\".");
        }

        AssertExpectedMessage(result.Message, expectedMessage);
        return result.Data;
    }

    /// <summary>
    /// Asserts that the result failed and optionally verifies the status and message.
    /// </summary>
    public static Result<T> ShouldFail<T>(
        this Result<T> result,
        ResultStatus expectedStatus = ResultStatus.BadRequest,
        string? expectedMessage = null)
    {
        if (result.Status != expectedStatus)
        {
            throw new ResultAssertionException(
                $"Expected result status {expectedStatus}, but got {result.Status} with message \"{result.Message}\".");
        }

        AssertExpectedMessage(result.Message, expectedMessage);
        return result;
    }

    private static void AssertExpectedMessage(string? actualMessage, string? expectedMessage)
    {
        if (expectedMessage is not null && !string.Equals(actualMessage, expectedMessage, StringComparison.Ordinal))
        {
            throw new ResultAssertionException(
                $"Expected result message \"{expectedMessage}\", but got \"{actualMessage}\".");
        }
    }
}
