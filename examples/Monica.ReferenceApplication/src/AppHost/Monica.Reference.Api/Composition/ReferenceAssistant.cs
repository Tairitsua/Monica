#if REFERENCE_ASSISTANT
using System.Text.Json;
using Monica.AI.Assistant.UI;
using Monica.AI.Models;
using Monica.AI.Providers;
using Monica.Configuration.Bootstrap;
using Monica.Core;
using Monica.Core.Authorization.Models;
using Monica.Core.Modularity.Abstractions;
using Monica.Modules;
using Monica.Reference.Api.Configurations;

namespace Monica.Reference.Api.Composition;

/// <summary>Opt-in local development example. The unmodified Product library has no AI dependencies.</summary>
internal static class ReferenceAssistant
{
    internal static void AddReferenceAssistant(this IMonicaBuilder monica, IConfiguration configuration)
    {
        var model = configuration["AI:Model"] ?? "gpt-4o-mini";
        monica.AddAuthorization(auth => auth.For(AIPermissions.Chat).AllowAnonymous());
        monica.AddAI(ai => ai.StorageRootPath = Path.Combine(AppContext.BaseDirectory, "assistant-data"))
            .AddOpenAIProvider(options =>
            {
                options.ApiKey = configuration["AI:ApiKey"] ?? throw new InvalidOperationException("Specify AI:ApiKey for this development sample.");
                options.BaseUrl = configuration["AI:BaseUrl"];
                options.ApiMode = configuration.GetValue("AI:ApiMode", OpenAIProviderApiMode.Chat);
                options.Models = [new LLMModelInfo
                {
                    ModelName = model, ContextWindow = 16000, SupportsTools = true,
                    SupportsImage = configuration.GetValue<bool?>("AI:SupportsImage")
                }];
                options.DefaultModel = model;
            });
        monica.AddAISkillSystem().UseTools(tools =>
        {
            tools.IncludeApplicationOperations(operation => operation.DomainId == "Ordering");
            tools.IncludeFrameworkTools(permission => permission.Effect == PermissionEffect.Read &&
                (!permission.Traits.HasFlag(PermissionTraits.Sensitive) || permission.Name == ObservableInstancePermissions.View));
        });
        monica.AddAIAssistant(options => options.Observations.Add(
            new AssistantObservation("ordering.orders", "ordering_query_get_orders", ContainsOrder)));
#if REFERENCE_DIAGNOSTICS
        if (monica.GetStartupOptions<OptionsReferenceUI>().EnableDiagnostics)
        {
            monica.AddAuthorization(auth => auth.For(JobSchedulerPermissions.View, ConfigurationPermissions.View,
                ObservableInstancePermissions.View).AllowAnonymous());
            monica.AddAIUI();
            monica.AddJobSchedulerUI();
            monica.AddObservableInstanceUI();
        }
#endif
    }

    private static bool ContainsOrder(JsonElement result, JsonElement parameters) =>
        parameters.TryGetProperty("orderId", out var selected) && selected.ValueKind == JsonValueKind.String &&
        selected.TryGetGuid(out var id) && result.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array &&
        data.EnumerateArray().Any(row => row.TryGetProperty("id", out var key) && key.TryGetGuid(out var order) && order == id);
}
#endif
