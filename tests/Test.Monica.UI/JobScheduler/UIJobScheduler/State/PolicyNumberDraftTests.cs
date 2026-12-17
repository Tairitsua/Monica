using Monica.JobScheduler.UI.UIJobScheduler.State;
using Test.Monica.JobScheduler.UI.Infrastructure;
using Xunit;

namespace Test.Monica.JobScheduler.UI.UIJobScheduler.State;

public sealed class PolicyNumberDraftTests
{
    [Fact]
    public async Task MalformedAndClearedDrafts_HaveDistinctSemanticsForEveryField()
    {
        var state = await NewStateAsync();
        foreach (var field in Enum.GetValues<PolicyNumber>())
        {
            var row = new PolicyNumberDraft(field, state);
            row.Edit(state, "6");
            var accepted = state.CreateOperationalPolicyChange();
            foreach (var malformed in new[] { "12e", "--", "1,25", "99999999999999999999999" })
            {
                row.Edit(state, malformed);
                Assert.False(row.IsValid);
                Assert.Equal(malformed, row.Text);
                Assert.Equal(accepted.Overrides, state.CreateOperationalPolicyChange().Overrides);
            }
            row.Edit(state, " ");
            Assert.True(row.IsValid);
            Assert.False(state.CanSaveOperationalPolicy);
            row.Edit(state, "0");
            Assert.Equal(field is PolicyNumber.MaxRecords or PolicyNumber.RetryCount, row.IsValid);
            row.Edit(state, "");
            Assert.False(state.CanSaveOperationalPolicy);
        }
    }

    [Theory]
    [InlineData("1.25", 750000000L)]
    [InlineData("1e1", 6000000000L)]
    [InlineData("0.0000000025", 2L)]
    [InlineData("0.0000000075", 4L)]
    public async Task ValidTimeout_PreservesTickPrecisionAndInvariantInput(string text, long ticks)
    {
        var state = await NewStateAsync();
        var row = new PolicyNumberDraft(PolicyNumber.ExecutionTimeout, state);
        row.Edit(state, text);
        Assert.True(row.IsValid);
        Assert.Equal(ticks, state.CreateOperationalPolicyChange().Overrides.MaxExecutionTimeoutOverride?.Ticks);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("0.0000000005")]
    [InlineData("15372286729")]
    public async Task InvalidTimeout_CannotEraseAnAcceptedOverride(string text)
    {
        var state = await NewStateAsync();
        var row = new PolicyNumberDraft(PolicyNumber.ExecutionTimeout, state);
        row.Edit(state, "1e1");
        row.Edit(state, text);
        Assert.Equal(PolicyInputError.Timeout, row.Error);
        Assert.Equal(TimeSpan.FromMinutes(10), state.EffectiveTimeout);
    }

    [Fact]
    public async Task Conflict_PreservesLocalSpellingAndReplacesOnlyAdoptedRows()
    {
        var state = await NewStateAsync();
        var timeout = new PolicyNumberDraft(PolicyNumber.ExecutionTimeout, state);
        var days = new PolicyNumberDraft(PolicyNumber.MaxDays, state);
        timeout.Edit(state, "1e1");
        var latest = state.Definition with
        {
            Policy = state.Definition.Policy with
            {
                ConcurrencyStamp = "other",
                Overrides = state.Definition.Policy.Overrides with { MaxRetentionDays = 30 }
            }
        };
        state.RebaseAfterConflict(latest, null, DateTimeOffset.UtcNow, operationalPolicyOnly: true);
        timeout.Rebase(state);
        days.Rebase(state);

        Assert.Equal("1e1", timeout.Text);
        Assert.Equal("30", days.Text);
        Assert.Equal("other", state.CreateOperationalPolicyChange().ExpectedConcurrencyStamp);
    }

    private static async Task<JobPolicyEditorState> NewStateAsync()
    {
        var boundary = new SchedulerStateTestBoundary();
        var token = TestContext.Current.CancellationToken;
        await boundary.SeedAsync(token);
        var definition = await boundary.Store.GetDefinitionAsync(SchedulerStateTestBoundary.Scope,
            SchedulerStateTestBoundary.Owner, SchedulerStateTestBoundary.Job, token);
        return JobPolicyEditorState.Create(definition!, null, DateTimeOffset.UtcNow);
    }
}
