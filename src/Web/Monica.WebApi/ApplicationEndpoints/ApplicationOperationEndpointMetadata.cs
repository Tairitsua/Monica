using Microsoft.AspNetCore.Builder;
using Monica.ApplicationModel.Models;

namespace Monica.WebApi.ApplicationEndpoints;

/// <summary>Identifies the application operation and the specific HTTP binding selected by routing.</summary>
public sealed record ApplicationOperationEndpointMetadata(ApplicationOperationDefinition Operation, OperationHttpBinding Binding);

/// <summary>Associates application operation metadata with ASP.NET Core endpoint routing.</summary>
public static class ApplicationOperationEndpointConventionExtensions
{
    /// <summary>Marks an endpoint for application-operation transport admission and documentation.</summary>
    /// <remarks>Register the ApplicationEndpoints module to install the admission middleware.</remarks>
    public static TBuilder WithApplicationOperation<TBuilder>(this TBuilder builder,
        ApplicationOperationDefinition operation, OperationHttpBinding binding)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new ApplicationOperationEndpointMetadata(operation, binding));
}
