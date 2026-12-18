using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ReserveCore.Domain.Exceptions;

namespace ReserveCore.Infrastructure.Security;

public static class ClaimsPrincipalExtensions
{
    public static int GetUserId(this ClaimsPrincipal principal)
    {
        var raw = principal.FindFirstValue(ClaimTypes.NameIdentifier)
                  ?? principal.FindFirstValue(JwtRegisteredClaimNames.Sub);

        if (string.IsNullOrWhiteSpace(raw) || !int.TryParse(raw, out var userId))
        {
            throw new UnauthorizedDomainException("Authenticated user identifier is missing or invalid.");
        }

        return userId;
    }
}
