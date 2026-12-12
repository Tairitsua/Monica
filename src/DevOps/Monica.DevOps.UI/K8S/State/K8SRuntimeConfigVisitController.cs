using Monica.Core.Results;
using Monica.DevOps.K8S.Facades;
using Monica.DevOps.K8S.Models;

namespace Monica.DevOps.UI.K8S.State;

/// <summary>Owns a credential-free baseline and any replacement password typed during this visit.</summary>
internal sealed class K8SRuntimeConfigVisitController(K8SFacade facade, Func<Task> publish) : K8SVisitController(publish)
{
    internal K8SRuntimeConfigInfo? Baseline { get; private set; }
    internal K8SRuntimeConfigUpdate? Draft { get; private set; }
    internal bool HasPassword => Baseline?.HasPassword == true;

    // Keep the operator's text intact and parse only the edited field for the live preview.
    internal string MasterAddresses
    {
        get;
        set { field = value; Draft!.MasterNodes = K8SRuntimeConfig.ParseMultiValue(value); }
    } = string.Empty;
    internal string WorkerAddresses
    {
        get;
        set { field = value; Draft!.WorkerNodes = K8SRuntimeConfig.ParseMultiValue(value); }
    } = string.Empty;
    internal string NamespaceScope
    {
        get;
        set { field = value; Draft!.NamespaceScope = K8SRuntimeConfig.ParseMultiValue(value); }
    } = string.Empty;
    internal string NameKeywords
    {
        get;
        set { field = value; Draft!.SensitiveOperationNameRestrictions = K8SRuntimeConfig.ParseMultiValue(value); }
    } = string.Empty;

    internal bool ShowPassword { get; set; }
    internal string? Failure { get; private set; }
    internal bool ReloadFailed { get; private set; }
    internal bool Saved { get; private set; }
    internal bool IsDirty => ChangedFields.Count > 0;

    internal IReadOnlyList<K8SRuntimeConfigField> ChangedFields
    {
        get
        {
            if (Draft is not { } draft || Baseline is null) return [];
            var changed = new List<K8SRuntimeConfigField>();
            if (draft.ExecutionNode.Trim() != Baseline.ExecutionNode) changed.Add(K8SRuntimeConfigField.ExecutionNode);
            if (draft.ResolveUserName() != Baseline.UserName) changed.Add(K8SRuntimeConfigField.UserName);
            if (!string.IsNullOrWhiteSpace(draft.Password) || draft.ClearPassword) changed.Add(K8SRuntimeConfigField.Password);
            if (!draft.MasterNodes.SequenceEqual(Baseline.MasterNodes)) changed.Add(K8SRuntimeConfigField.MasterNodes);
            if (!draft.WorkerNodes.SequenceEqual(Baseline.WorkerNodes)) changed.Add(K8SRuntimeConfigField.WorkerNodes);
            if (!draft.NamespaceScope.SequenceEqual(Baseline.NamespaceScope)) changed.Add(K8SRuntimeConfigField.NamespaceScope);
            if (!draft.SensitiveOperationNameRestrictions.SequenceEqual(Baseline.SensitiveOperationNameRestrictions))
                changed.Add(K8SRuntimeConfigField.Keywords);
            return changed;
        }
    }
    internal bool AllowsAllNamespaces => Baseline?.NamespaceScope.Count == 0;

    internal Task LoadAsync() => RunAsync(async token =>
    {
        Saved = false;
        ReloadFailed = false;
        var response = await facade.GetRuntimeConfigAsync(token);
        token.ThrowIfCancellationRequested();
        var config = response.Data;
        if (response.IsFailure() || config is null)
        {
            Failure = response.Message ?? string.Empty;
            ReloadFailed = Draft is not null;
            return;
        }
        Adopt(config);
    });

    internal Task SaveAsync() => RunAsync(async token =>
    {
        if (Draft is null) return;
        var response = await facade.SaveRuntimeConfigAsync(Draft, token);
        token.ThrowIfCancellationRequested();
        if (response.IsFailure() || response.Data is not { } saved)
        {
            Failure = response.Message ?? string.Empty;
            Saved = false;
            return;
        }
        Adopt(saved);
        Saved = true;
    });

    private void Adopt(K8SRuntimeConfigInfo config)
    {
        if (Draft is not null) Draft.Password = string.Empty;
        Baseline = config;
        Draft = new()
        {
            Provider = config.Provider,
            ExecutionNode = config.ExecutionNode,
            UserName = config.UserName
        };
        MasterAddresses = string.Join(Environment.NewLine, config.MasterNodes);
        WorkerAddresses = string.Join(Environment.NewLine, config.WorkerNodes);
        NamespaceScope = string.Join(Environment.NewLine, config.NamespaceScope);
        NameKeywords = string.Join(Environment.NewLine, config.SensitiveOperationNameRestrictions);
        ShowPassword = false;
        Failure = null;
        ReloadFailed = false;
    }

    protected override void RetireEvidence()
    {
        if (Draft is not null) Draft.Password = string.Empty;
        Draft = null;
        Baseline = null;
    }
}

internal enum K8SRuntimeConfigField { ExecutionNode, UserName, Password, MasterNodes, WorkerNodes, NamespaceScope, Keywords }
