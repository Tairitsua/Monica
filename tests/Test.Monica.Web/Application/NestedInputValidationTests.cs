using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Monica.Application.Validation;
using Monica.ApplicationModel.Models;
using Monica.Core.Execution;
using Xunit;

namespace Test.Monica.Application;

public sealed class NestedInputValidationTests
{
    [Fact]
    public async Task Validate_WhenChildrenAreValidOrCyclic_ShouldSucceed()
    {
        var input = new Input { Child = new Child { Name = "valid" } };
        input.Child.Next = input.Child;
        Assert.True(await ValidateAsync(input));
    }

    [Fact]
    public async Task Validate_WhenChildrenAreShared_ShouldUseTheirJsonPathsWithoutCarrierPrefixes()
    {
        var child = new Child();
        var errors = await Assert.ThrowsAsync<RequestValidationException>(() =>
            ValidateAsync(new Input { Child = child, Children = [new Child { Name = "valid" }, child] }));
        var paths = errors.ValidationErrors.SelectMany(result => result.MemberNames).Order().ToArray();
        Assert.Equal(["child.email", "children[1].email"], paths);
    }

    private static async Task<bool> ValidateAsync(Input input)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var descriptor = ExecutionDescriptor.ForOperation<(int, Input), bool>("Test.Validate", typeof(NestedInputValidationTests),
            typeof(NestedInputValidationTests).GetMethod(nameof(ValidateAsync), System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static)!, null, OperationIntent.Command);
        var context = new ExecutionContext<(int, Input)>(descriptor, (42, input));
        context.Features.Set(new OperationInput(input));
        return await new ApplicationValidationBehavior<(int, Input), bool>(services).ExecuteAsync(context, () => Task.FromResult(true));
    }

    private sealed class Input
    {
        public Child? Child { get; set; }
        public Child[] Children { get; set; } = [];
    }

    private sealed class Child
    {
        [Required, JsonPropertyName("email")] public string? Name { get; set; }
        public Child? Next { get; set; }
    }
}
