using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Monica.Core.Execution;
using Monica.JobScheduler;
using Monica.JobScheduler.Abstractions;
using Monica.JobScheduler.Models;
using Monica.JobScheduler.Services;
using Xunit;

namespace Test.Monica.JobScheduler.Services;

public sealed class JobExecutorExecutionPipelineTests
{
    [Fact]
    public async Task ExecuteRecurringJobAsync_ShouldWrapExactlyOneUserCodeAttempt()
    {
        var pipeline = new RecordingPipeline();
        await using var provider = CreateProvider(pipeline, services =>
            services.AddScoped<RecordingRecurringJob>());
        await using var scope = provider.CreateAsyncScope();
        var executor = new JobExecutor();

        await executor.ExecuteRecurringJobAsync(new JobExecutionContext
        {
            InstanceId = "recurring-1",
            ServiceProvider = scope.ServiceProvider,
            JobType = typeof(RecordingRecurringJob),
            CancellationToken = TestContext.Current.CancellationToken
        });

        pipeline.Invocations.Should().Be(1);
        pipeline.Descriptor.Point.Should().Be(JobSchedulerExecutionPoints.RecurringAttempt);
        pipeline.Descriptor.TransactionMode.Should().Be(ExecutionTransactionMode.Inherit);
        pipeline.Feature.Should().Be(new JobExecutionFeature("recurring-1", JobType.Recurring));
        scope.ServiceProvider.GetRequiredService<RecordingRecurringJob>().Invocations.Should().Be(1);
    }

    [Fact]
    public async Task ExecuteRecurringJobAsync_ShouldHonorTransactionDeclaredOnExecuteMethod()
    {
        var pipeline = new RecordingPipeline();
        await using var provider = CreateProvider(pipeline, services => services.AddScoped<ExpiringOrdersJob>());
        await using var scope = provider.CreateAsyncScope();

        await new JobExecutor().ExecuteRecurringJobAsync(new JobExecutionContext
        {
            InstanceId = "expire-orders",
            ServiceProvider = scope.ServiceProvider,
            JobType = typeof(ExpiringOrdersJob),
            CancellationToken = TestContext.Current.CancellationToken
        });

        pipeline.Descriptor.TransactionMode.Should().Be(ExecutionTransactionMode.Automatic);
        pipeline.Descriptor.TransactionDbContextTypes.Should().Equal(typeof(OrdersDbContext));
    }

    [Fact]
    public async Task ExecuteTriggeredJobAsync_WhenJobHasNoLogger_ShouldBindHistoryOnlyForTheAttempt()
    {
        await using var provider = CreateProvider(new RecordingPipeline(), services =>
        {
            services.AddScoped<JobExecutionScope>();
            services.AddScoped<IJobExecutionContext>(provider => provider.GetRequiredService<JobExecutionScope>());
            services.AddScoped<HistoryJob>();
        });
        await using var scope = provider.CreateAsyncScope();
        var token = TestContext.Current.CancellationToken;
        var entries = new List<string>();
        var args = new TestArguments("snapshot complete");

        await new JobExecutor().ExecuteTriggeredJobAsync(new JobExecutionContext
        {
            InstanceId = "triggered-history",
            ServiceProvider = scope.ServiceProvider,
            JobType = typeof(HistoryJob),
            JobArgs = args,
            CancellationToken = token,
            WriteExecutionLogAsync = (message, _, _, _) =>
            {
                entries.Add(message);
                return Task.CompletedTask;
            }
        });

        entries.Should().Equal(args.Value);
        var job = scope.ServiceProvider.GetRequiredService<HistoryJob>();
        Assert.Equal("triggered-history", job.ObservedInstanceId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => job.ExecuteAsync(args, token));
    }

    [Fact]
    public async Task ExecuteTriggeredJobAsync_WhenUserCodeFails_ShouldPreserveExceptionIdentity()
    {
        var expected = new TestJobException("failure");
        var pipeline = new RecordingPipeline();
        await using var provider = CreateProvider(pipeline, services =>
            services.AddTransient(_ => new FailingTriggeredJob(expected)));
        await using var scope = provider.CreateAsyncScope();
        var executor = new JobExecutor();
        var context = new JobExecutionContext
        {
            InstanceId = "triggered-1",
            ServiceProvider = scope.ServiceProvider,
            JobType = typeof(FailingTriggeredJob),
            JobArgs = new TestArguments("value"),
            CancellationToken = TestContext.Current.CancellationToken
        };

        Func<Task> execute = () => executor.ExecuteTriggeredJobAsync(context);

        var assertion = await execute.Should().ThrowAsync<TestJobException>();
        assertion.Which.Should().BeSameAs(expected);
        pipeline.Invocations.Should().Be(1);
        pipeline.Descriptor.Point.Should().Be(JobSchedulerExecutionPoints.TriggeredAttempt);
        pipeline.Descriptor.TransactionMode.Should().Be(ExecutionTransactionMode.Inherit);
        pipeline.Feature.Should().Be(new JobExecutionFeature("triggered-1", JobType.Triggered));
    }

    private static ServiceProvider CreateProvider(
        IExecutionPipeline pipeline,
        Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => pipeline);
        configure(services);
        return services.BuildServiceProvider();
    }

    private sealed class RecordingPipeline : IExecutionPipeline
    {
        public int Invocations { get; private set; }

        public ExecutionDescriptor Descriptor { get; private set; } = null!;

        public JobExecutionFeature? Feature { get; private set; }

        public Task<TResult> ExecuteAsync<TInput, TResult>(
            ExecutionDescriptor descriptor,
            TInput input,
            object? target,
            ExecutionDelegate<TResult> terminal,
            CancellationToken cancellationToken = default,
            ExecutionFeatureCollection? features = null)
        {
            Record(descriptor, features);
            return terminal();
        }

        public Task ExecuteAsync<TInput>(
            ExecutionDescriptor descriptor,
            TInput input,
            object? target,
            Func<Task> terminal,
            CancellationToken cancellationToken = default,
            ExecutionFeatureCollection? features = null)
        {
            Record(descriptor, features);
            return terminal();
        }

        private void Record(ExecutionDescriptor descriptor, ExecutionFeatureCollection? features)
        {
            Invocations++;
            Descriptor = descriptor;
            Feature = features?.GetRequired<JobExecutionFeature>();
        }
    }

    private sealed class RecordingRecurringJob : IJob
    {
        public int Invocations { get; private set; }

        public Task ExecuteAsync(CancellationToken cancellationToken)
        {
            Invocations++;
            return Task.CompletedTask;
        }
    }

    private sealed class OrdersDbContext : DbContext;

    private sealed class ExpiringOrdersJob : IJob
    {
        [ExecutionTransaction(ExecutionTransactionMode.Automatic, DbContextTypes = [typeof(OrdersDbContext)])]
        public Task ExecuteAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed record TestArguments(string Value);

    private sealed class HistoryJob(IJobExecutionContext context) : IJob<TestArguments>
    {
        public string? ObservedInstanceId { get; private set; }
        public Task ExecuteAsync(TestArguments parameters, CancellationToken cancellationToken)
        {
            ObservedInstanceId = context.InstanceId;
            return context.RecordExecutionLogAsync(parameters.Value, cancellationToken: cancellationToken);
        }
    }

    private sealed class FailingTriggeredJob(Exception exception) : IJob<TestArguments>
    {
        public Task ExecuteAsync(TestArguments parameters, CancellationToken cancellationToken)
        {
            return Task.FromException(exception);
        }
    }

    private sealed class TestJobException(string message) : Exception(message);
}
