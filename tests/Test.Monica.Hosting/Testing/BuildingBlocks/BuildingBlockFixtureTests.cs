using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Monica.Application.Abstractions;
using Monica.Testing.BuildingBlocks;
using Xunit;

namespace Test.Monica.Testing.BuildingBlocks;

public sealed class BuildingBlockFixtureTests
{
    [Fact]
    public async Task Build_WhenComposingServices_ShouldShareScopedCollaboratorsAndProvideTypedLogging()
    {
        await using var fixture = BuildingBlockFixtures.DomainService<Consumer>()
            .WithBuildingBlock<IWorker, Worker>()
            .WithBuildingBlock<Dependency>()
            .Build();

        var worker = fixture.Services.GetRequiredService<Worker>();
        Assert.Same(worker, fixture.BuildingBlock.Worker);
        Assert.Same(fixture.Services.GetRequiredService<Dependency>(), worker.Dependency);
        Assert.Same(fixture.Services.GetRequiredService<ILogger<Worker>>(), worker.HostLogger);
    }

    private sealed class Consumer(IWorker worker) : DomainService
    {
        public IWorker Worker { get; } = worker;
    }

    private interface IWorker;

    private sealed class Worker(Dependency dependency, ILogger<Worker> logger) : DomainService, IWorker
    {
        public Dependency Dependency { get; } = dependency;
        public ILogger<Worker> HostLogger { get; } = logger;
    }

    private sealed class Dependency;
}
