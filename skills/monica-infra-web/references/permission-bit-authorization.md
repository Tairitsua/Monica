# Encode a stable set of grants

Use this optional application template when the issuer and readers can agree on permanent positions. A string of `0` and `1` characters costs one character per position. It can be smaller than repeated long names for dense grants. Measure real tokens and prefer [named claims](application-authorization.md) for sparse or frequently changing catalogs.

## Map names to positions

Keep the [same permission declarations](application-authorization.md#configure-a-host) and replace `OrderGrantHandler` with `OrderBitHandler` in the registration. Both sides share the following code. Sign `OrderBitHandler.Encode(grantedNames)` into the authenticated identity. The example reserves position two for a retired permission. Positions in the contract start at one.

```csharp
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Monica.Core.Authorization;
using Monica.Core.Authorization.Models;

public sealed class OrderBitHandler : AuthorizationHandler<PermissionGrantRequirement>
{
    private const string ClaimType = "orders.bits";
    private static readonly Dictionary<string, int> Positions = new(StringComparer.Ordinal)
    {
        ["Orders.View"] = 1,
        ["Orders.Approve"] = 3
    };

    public static Claim Encode(IEnumerable<string> grants)
    {
        var bits = new string('0', Positions.Values.Max()).ToCharArray();
        foreach (var name in grants)
            if (Positions.TryGetValue(name, out var position)) bits[position - 1] = '1';
        return new Claim(ClaimType, new string(bits));
    }

    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, PermissionGrantRequirement requirement)
    {
        var permission = requirement.Permission;
        if (permission is { Scope: PermissionScope.Application, Group: "Orders" } &&
            Positions.TryGetValue(permission.Name, out var position) &&
            context.User.Identities.Any(identity => identity.IsAuthenticated &&
                identity.FindFirst(ClaimType)?.Value is { } bits &&
                bits.Length >= position && bits[position - 1] == '1'))
            context.Succeed(requirement);

        return Task.CompletedTask;
    }
}
```

An old `1` grants view only. `001` grants approval only. The reserved position in `010` grants nothing. Missing claims, short strings and characters other than `1` never grant the affected permission. Use exactly one claim of this type per identity from the trusted issuer.

Keep identifiers and positions stable across databases, rolling deployments and unexpired tokens. Append new positions, preserve holes and test historical encodings. Use a new claim type for an incompatible layout. Give each data dimension its own claim type. A data filter for regions or message categories cannot authorize a business operation. The [same grant and revocation rules](application-authorization.md#keep-the-decision-current) apply to both representations.
