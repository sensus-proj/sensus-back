using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Sensus.Application.Common.Interfaces;
using Sensus.Domain.Enums;

namespace Sensus.Api.Services;

/// <summary>
/// Extrae la identidad del usuario actual a partir del HttpContext.
/// </summary>
public sealed class CurrentUserService : ICurrentUserService
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public CurrentUserService(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    private ClaimsPrincipal? User => _httpContextAccessor.HttpContext?.User;

    public string? UserId =>
        User?.FindFirstValue(ClaimTypes.NameIdentifier) ??
        User?.FindFirstValue("sub");

    public string? FullName =>
        User?.FindFirstValue(ClaimTypes.Name) ??
        User?.FindFirstValue("name");

    public string? Email =>
        User?.FindFirstValue(ClaimTypes.Email) ??
        User?.FindFirstValue("email");

    public IReadOnlyList<string> Roles =>
        User?.FindAll(ClaimTypes.Role)
            .Concat(User?.FindAll("role") ?? [])
            .Select(c => c.Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

    public bool IsAuthenticated =>
        User?.Identity?.IsAuthenticated ?? false;

    public bool IsGuest =>
        Roles.Contains(RoleType.Invitado, StringComparer.OrdinalIgnoreCase);

    public bool IsMerchant =>
        Roles.Contains(RoleType.Comerciante, StringComparer.OrdinalIgnoreCase);

    public string? TokenId =>
        User?.FindFirstValue(JwtRegisteredClaimNames.Jti) ??
        User?.FindFirstValue("jti");

    public DateTime? TokenExpiresAtUtc
    {
        get
        {
            string? rawExp = User?.FindFirstValue(JwtRegisteredClaimNames.Exp) ??
                             User?.FindFirstValue("exp");
            if (long.TryParse(rawExp, NumberStyles.Integer, CultureInfo.InvariantCulture, out long expSeconds))
            {
                return DateTimeOffset.FromUnixTimeSeconds(expSeconds).UtcDateTime;
            }

            return null;
        }
    }
}
