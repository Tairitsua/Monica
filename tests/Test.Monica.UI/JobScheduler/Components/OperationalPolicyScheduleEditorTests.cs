using AwesomeAssertions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Monica.JobScheduler.UI.Localization;
using Monica.JobScheduler.UI.Components;
using Monica.JobScheduler.UI.Support;
using Monica.UI.Shared.Services;
using Test.Monica.JobScheduler.UI.Infrastructure;
using Xunit;

namespace Test.Monica.JobScheduler.UI.Components;

public sealed class OperationalPolicyScheduleEditorTests
{
    private static readonly DateTimeOffset OBSERVED_AT =
        new(2026, 8, 17, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Description_WhenDraftChanges_ShouldRenderNewDescriptionImmediately()
    {
        await using var context = new JobSchedulerUiTestContext();
        var localizer = context.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();
        var draft = CreateDraft();
        var cut = context.Render<OperationalPolicyScheduleEditor>(parameters => parameters
            .Add(component => component.Draft, draft));

        var initial = CronDescriptionFormatter.DescribeOrNull("0 */5 * * * *", localizer)!;
        cut.Markup.Should().Contain(initial);

        draft.SetExpression("0 */15 * * * *");
        cut.Render(parameters => parameters.Add(component => component.Draft, draft));

        var latest = CronDescriptionFormatter.DescribeOrNull("0 */15 * * * *", localizer)!;
        latest.Should().NotBe(initial);
        cut.Markup.Should().Contain(latest).And.NotContain(initial);
    }

    [Fact]
    public async Task CronDescriptionBadge_WhenDescriptionIsResolved_ShouldSupplyTooltipDuringFirstRender()
    {
        await using var context = new JobSchedulerUiTestContext();
        var localizer = context.Services.GetRequiredService<IStringLocalizer<JobSchedulerResource>>();
        var cut = context.Render<CronDescriptionBadge>(parameters => parameters
            .Add(component => component.Expression, "@daily")
            .Add(component => component.ShowExpression, false)
            .Add(component => component.ResolveDescription, true));

        cut.Find("button").GetAttribute("aria-label").Should()
            .Be(CronDescriptionFormatter.DescribeOrNull("@daily", localizer));
        cut.FindAll("code").Should().BeEmpty();
    }

    [Fact]
    public async Task PreviewLoop_WhenClockPassesOccurrenceWhileIdle_ShouldAdvanceAndJoinOnDisposal()
    {
        var clock = new ControllableTimeProvider(OBSERVED_AT);
        await using var context = new JobSchedulerUiTestContext(timeProvider: clock);
        var sharedTimerCount = clock.ActiveTimerCount;
        var draft = CreateDraft();
        var cut = context.Render<OperationalPolicyScheduleEditor>(parameters => parameters
            .Add(component => component.Draft, draft));
        cut.WaitForAssertion(() =>
        {
            draft.ProposedNextOccurrenceUtc.Should().Be(OBSERVED_AT.AddMinutes(5));
        });

        // Serialize the clock jump with the preview loop's deadline calculation and timer registration.
        await cut.InvokeAsync(() => clock.Advance(TimeSpan.FromMinutes(6)));

        cut.WaitForAssertion(() =>
        {
            draft.ProposedNextOccurrenceUtc.Should().Be(OBSERVED_AT.AddMinutes(10));
            draft.ProposedNextOccurrenceUtc.Should().BeAfter(clock.GetUtcNow());
            cut.Find(".schedule-editor__preview-scroll tbody").TextContent.Should()
                .Contain(context.Services.GetRequiredService<MoTimeFormatter>()
                    .FormatWallTime(draft.ToScheduleTime(OBSERVED_AT.AddMinutes(10))));
        });

        await cut.Instance.DisposeAsync();
        cut.Dispose();

        clock.ActiveTimerCount.Should().Be(sharedTimerCount);
    }

    [Fact]
    public async Task SimpleEveryMinute_WhenExpressionModeChanges_ShouldNeverApplyHiddenSeconds()
    {
        await using var context = new JobSchedulerUiTestContext();
        var draft = CreateDraft();
        var cut = context.Render<OperationalPolicyScheduleEditor>(parameters => parameters
            .Add(component => component.Draft, draft));
        var seconds = cut.Find("select[aria-label='Policy:Schedule:Fields:Second']");
        seconds.Change("7");

        draft.SetMode(CronExpressionMode.FiveFields).IsSuccess.Should().BeTrue();
        cut.Render(parameters => parameters.Add(component => component.Draft, draft));
        cut.FindAll("select[aria-label='Policy:Schedule:Fields:Second']").Should().BeEmpty();

        draft.SetMode(CronExpressionMode.SixFieldsWithSeconds).IsSuccess.Should().BeTrue();
        cut.Render(parameters => parameters.Add(component => component.Draft, draft));

        var selected = (AngleSharp.Html.Dom.IHtmlSelectElement)cut.Find("select[aria-label='Policy:Schedule:Fields:Second']");
        selected.Value.Should().Be("7");
    }

    private static CronPolicyDraft CreateDraft() => CronPolicyDraft.Create(
        "0 */5 * * * *",
        null,
        "UTC",
        null,
        null,
        false,
        null,
        false,
        null,
        OBSERVED_AT,
        OBSERVED_AT.AddMinutes(5));

    private sealed class ControllableTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private readonly object _gate = new();
        private readonly List<ControllableTimer> _timers = [];
        private DateTimeOffset _utcNow = utcNow;

        internal int ActiveTimerCount
        {
            get
            {
                lock (_gate)
                {
                    return _timers.Count(timer => timer.IsActive);
                }
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_gate)
            {
                return _utcNow;
            }
        }

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            var timer = new ControllableTimer(this, callback, state, dueTime, period);
            lock (_gate)
            {
                _timers.Add(timer);
            }

            return timer;
        }

        internal void Advance(TimeSpan elapsed)
        {
            ControllableTimer[] dueTimers;
            lock (_gate)
            {
                _utcNow += elapsed;
                dueTimers = _timers.Where(timer => timer.IsDue(_utcNow)).ToArray();
            }

            foreach (var timer in dueTimers)
            {
                timer.Fire();
            }
        }

        private sealed class ControllableTimer : ITimer
        {
            private readonly ControllableTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private TimeSpan _period;
            private DateTimeOffset? _dueAtUtc;
            private bool _disposed;

            internal ControllableTimer(
                ControllableTimeProvider owner,
                TimerCallback callback,
                object? state,
                TimeSpan dueTime,
                TimeSpan period)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                Change(dueTime, period);
            }

            internal bool IsActive => !_disposed && _dueAtUtc is not null;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_owner._gate)
                {
                    if (_disposed)
                    {
                        return false;
                    }

                    _period = period;
                    _dueAtUtc = dueTime == Timeout.InfiniteTimeSpan
                        ? null
                        : _owner._utcNow + dueTime;
                    return true;
                }
            }

            internal bool IsDue(DateTimeOffset utcNow) => IsActive && _dueAtUtc <= utcNow;

            internal void Fire()
            {
                lock (_owner._gate)
                {
                    if (_disposed || _dueAtUtc is null || _dueAtUtc > _owner._utcNow)
                    {
                        return;
                    }

                    _dueAtUtc = _period == Timeout.InfiniteTimeSpan
                        ? null
                        : _owner._utcNow + _period;
                }

                _callback(_state);
            }

            public void Dispose()
            {
                lock (_owner._gate)
                {
                    _disposed = true;
                    _dueAtUtc = null;
                }
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
