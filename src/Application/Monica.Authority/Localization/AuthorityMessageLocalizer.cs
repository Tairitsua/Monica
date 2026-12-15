using Microsoft.Extensions.Localization;

namespace Monica.Authority.Localization;

public class AuthorityMessageLocalizer(IStringLocalizer<AuthorityResource> localizer)
{
    public string GetInvalidTokenMessage()
    {
        return localizer["Messages:InvalidToken"].Value;
    }

    public string GetCurrentSystemUserNotConfiguredMessage()
    {
        return localizer["Errors:CurrentSystemUserNotConfigured"].Value;
    }

    public string GetSystemUserEnumNotConfiguredMessage(object userEnum)
    {
        var enumType = userEnum.GetType();
        return localizer["Errors:SystemUserEnumNotConfigured", userEnum, enumType.FullName ?? enumType.Name].Value;
    }
}
