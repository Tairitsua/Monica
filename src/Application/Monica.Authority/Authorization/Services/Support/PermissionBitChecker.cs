using System.Reflection;
using System.Security.Claims;
using Monica.Authority.Authorization.Abstractions;
using Monica.ApplicationModel.Abstractions;

namespace Monica.Authority.Authorization.Services.Support;

/// <summary>
/// Binary permission bit checker where the first enum member acts as a placeholder and is excluded from permissions
/// </summary>
/// <typeparam name="TEnum"></typeparam>
/// <param name="claimTypes"></param>
public class PermissionBitChecker<TEnum>(string claimTypes) : IPermissionBitChecker<TEnum> where TEnum : struct, Enum
{
    public bool IsInBits(string permissionBits, string permissionNameOfEnum)
    {
        return Enum.TryParse(permissionNameOfEnum, false, out TEnum permissionEnum) && IsInBits(permissionBits, permissionEnum);
    }

    public bool IsInBits(string permissionBits, TEnum permissionEnum)
    {
        var index = Convert.ToInt32(permissionEnum) - 1;
        return permissionBits.ElementAtOrDefault(index) == '1';
    }

    public bool IsInBits(string permissionBits, params TEnum[] permissionEnums)
    {
        return permissionEnums.All(p => IsInBits(permissionBits, p));
    }

    public bool IsGranted(ClaimsPrincipal principal, string permissionNameOfEnum)
    {
        var bits = GetPermissionBits(principal);
        return IsInBits(bits, permissionNameOfEnum);
    }

    public bool IsGranted(ClaimsPrincipal principal, TEnum permissionEnum)
    {
        var bits = GetPermissionBits(principal);
        return IsInBits(bits, permissionEnum);
    }

    public bool IsGranted(ClaimsPrincipal principal, params TEnum[] permissionEnums)
    {
        var bits = GetPermissionBits(principal);
        return IsInBits(bits, permissionEnums);
    }

    public string GetPermissionBits(ClaimsPrincipal principal)
    {
        return principal.Claims.FirstOrDefault(p => p.Type == claimTypes)?.Value ?? "";
    }

    public string GetAdminPermissionBits()
    {
        var totalCount = Enum.GetValues<TEnum>().Length - 1;
        return new string('1', totalCount);
    }

    public Claim GetAdminClaim()
    {
        return new Claim(claimTypes, GetAdminPermissionBits());
    }

    public string ToPermissionBits(List<TEnum> permissionEnums)
    {
        var totalCount = Enum.GetValues<TEnum>().Length - 1;
        return string.Create(totalCount, permissionEnums, static (bits, permissions) =>
        {
            bits.Fill('0');
            foreach (var permission in permissions)
            {
                bits[Convert.ToInt32(permission) - 1] = '1';
            }
        });
    }

    public List<TEnum> GrantedList(string permissionBits)
    {
        return GrantedList(permissionBits, Enum.GetValues<TEnum>());
    }

    public List<TEnum> GrantedList(ClaimsPrincipal principal)
    {
        return GrantedList(GetPermissionBits(principal));
    }

    public List<TEnum> GrantedList(string permissionBits, params TEnum[] permissionScope)
    {
        var values = new List<TEnum>();
        foreach (var @enum in permissionScope)
        {
            if (Convert.ToInt32(@enum) is { } index and not 0)
            {
                var bit = permissionBits.ElementAtOrDefault(index - 1);
                if (bit == default) return values;
                if (bit == '1') values.Add(@enum);
            }
        }
        return values;
    }

    public List<TEnum> GrantedList(ClaimsPrincipal principal, params TEnum[] permissionScope)
    {
        return GrantedList(GetPermissionBits(principal), permissionScope);
    }

    public Claim ToClaim(List<TEnum> permissionEnums)
    {
        return new Claim(claimTypes, ToPermissionBits(permissionEnums));
    }

    public Dictionary<TEnum, IPermissionBitData> GetAllBitData()
    {
        var dict = new Dictionary<TEnum, IPermissionBitData>();
        var enumValues = Enum.GetValues<TEnum>();
        foreach (var e in enumValues)
        {
            var data = GetAttribute(e);
            if (data == null) continue;
            dict.Add(e, data);
        }
        return dict;
    }

    private IPermissionBitData? GetAttribute(TEnum e)
    {
        return typeof(TEnum).GetField(e.ToString())!.GetCustomAttributes().OfType<IPermissionBitData>().FirstOrDefault();
    }

    public (TEnum, IPermissionBitData)? GetBitData(string key)
    {
        if (!Enum.TryParse(key, false, out TEnum permissionEnum)) return null;
        if (Convert.ToInt32(permissionEnum) == 0) return null;
        var data = GetAttribute(permissionEnum);
        if (data == null)
            throw new InvalidOperationException(
                $"Enum value {typeof(TEnum).Name}.{permissionEnum} is missing the {nameof(IPermissionBitData)} attribute, so permission bit metadata cannot be read.");
        return (permissionEnum, data);
    }

    public IPermissionBitData? GetBitData(TEnum key)
    {
        if (Convert.ToInt32(key) == 0) return null;
        var data = GetAttribute(key);
        if (data == null)
            throw new InvalidOperationException(
                $"Enum value {typeof(TEnum).Name}.{key} is missing the {nameof(IPermissionBitData)} attribute, so permission bit metadata cannot be read.");
        return data;
    }
}
