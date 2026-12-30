using System.Security.Claims;
using Monica.Authority.Authentication.Models;

namespace Monica.Authority.Authentication.Abstractions;

/// <summary>Signs access tokens without opening refresh sessions.</summary>
public interface IAccessTokenIssuer
{
    /// <summary>Signs host-issued identity claims. The issuer owns the JWT envelope and expiry.</summary>
    IssuedAccessToken Issue(Claim[] claims);
}
