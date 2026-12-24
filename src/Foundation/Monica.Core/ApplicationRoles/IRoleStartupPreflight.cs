namespace Monica.Core.ApplicationRoles;

/// <summary>Participates in application-model preflight after placement freezes and before role registrations.</summary>
public interface IRoleStartupPreflight
{
    /// <summary>Validates frozen configuration synchronously, without resolving DI services. Failures prevent startup.</summary>
    void ValidateRoleStartup(MonicaApplication application, IRolePlacement placement);
}
