using System.Security.Claims;

namespace BuildingBlocks.Security;

public static class ClaimsPrincipalExtensions
{
    /// <summary>
    /// The authenticated user's id (the JWT "sub" claim, which Identity sets to the user's GUID), or null
    /// when it is absent or not a GUID. ASP.NET's JWT handler maps the inbound "sub" claim to
    /// <see cref="ClaimTypes.NameIdentifier"/> by default, but services may be configured either way,
    /// so both are accepted. Every ownership decision in the platform reads the caller's identity here
    /// - from the validated token, never from anything the client put in a request body.
    /// </summary>
    public static Guid? GetUserId(this ClaimsPrincipal principal)
    {
        var value = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        return Guid.TryParse(value, out var id) ? id : null;
    }
}
