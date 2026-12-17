using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Monica.Modules;
using Monica.WebApi.Swagger.Extensions;
using Monica.WebApi.Swagger.Models;

namespace Monica.WebApi.Swagger.Services.Support;

internal static class SwaggerOpenApiConfigurator
{
    internal static IReadOnlyList<SwaggerOpenApiDocument> RegisterDocuments(IServiceCollection services,
        ModuleSwaggerOption option, SwaggerDocumentCatalog catalog, OpenApiXmlDocumentation? documentation)
    {
        var extension = new SwaggerOpenApiGenerationBuilder();
        option.ExtendOpenApiAction?.Invoke(extension);
        var native = catalog.Documents.Select(document => new SwaggerOpenApiDocument(document.Name, catalog.GetOpenApiInfo(document))).ToArray();
        var documents = native.Concat(extension.Documents).ToArray();
        SwaggerDocumentCatalog.ValidateDocumentNames(documents.Select(document => document.Name));
        var enumTransformer = new SwaggerEnumSchemaTransformer(new(),
            documentation is null ? null : documentation.FindSummaryXml);

        foreach (var document in documents)
        {
            var monicaOwned = native.Contains(document);
            services.AddOpenApi(document.Name, options =>
            {
                options.CreateSchemaReferenceId = OpenApiSchemaReferenceIdFormatter.Create();
                if (monicaOwned || extension.InclusionPredicate is not null)
                    options.ShouldInclude = _ => true;

                options.AddSchemaTransformer<JsonConverterSchemaTransformer>();
                options.AddSchemaTransformer<ResultEnvelopeSchemaTransformer>();
                options.AddOperationTransformer<ApplicationOperationOpenApiTransformer>();
                options.AddOperationTransformer<ResultEnvelopeOperationTransformer>();
                if (documentation is not null)
                    options.IncludeXmlDocumentation(documentation, includeOperationGroupXmlComments: true);
                options.AddSchemaTransformer(enumTransformer);

                options.AddDocumentTransformer((model, _, _) =>
                {
                    model.Info = new OpenApiInfo(document.Info);
                    if (option.UseAuth) ConfigureJwtBearerSecurity(model);
                    return Task.CompletedTask;
                });

                foreach (var configure in extension.Configurations) configure(options);
                document.Configure?.Invoke(options);
                options.OpenApiVersion = OpenApiSpecVersion.OpenApi3_0;
                var configured = options.ShouldInclude;
                options.ShouldInclude = description =>
                    (!monicaOwned || catalog.ShouldInclude(document.Name, description)) &&
                    (extension.InclusionPredicate?.Invoke(document.Name, description) ?? true) &&
                    configured(description);
            });
        }
        return Array.AsReadOnly(documents);
    }

    private static void ConfigureJwtBearerSecurity(OpenApiDocument document)
    {
        document.AddComponent("Bearer", new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "Enter the JWT bearer token."
        });
        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference("Bearer", document)] = []
        });
    }
}
