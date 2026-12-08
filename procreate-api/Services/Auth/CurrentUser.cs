using System.Security.Claims;
using ProCreateApi.Models;

namespace ProCreateApi.Services.Auth;

/// <summary>
/// Who is making the request, read from the signed token and nothing else.
///
/// Every permission rule in the API answers from here. A role or a creator id
/// that arrived in the request body is a claim the client made about itself,
/// and is never trusted: the token is minted by <see cref="TokenIssuer"/> and
/// validated before a controller runs, so these are the only honest answers.
/// </summary>
public static class CurrentUser
{
    /// <summary>The signed-in account's id, or null when the token carries none.</summary>
    public static int? Id(this ClaimsPrincipal user) =>
        int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>The username the account signed in with.</summary>
    public static string Username(this ClaimsPrincipal user) =>
        user.Identity?.Name ?? string.Empty;

    /// <summary>
    /// Whether this session is still on the temporary password an
    /// administrator issued, and so may do nothing but change it.
    ///
    /// Read from the token rather than the account, so the check costs
    /// nothing on a request that was going to be allowed anyway. The claim is
    /// written only when it is true, and a token minted before it existed
    /// carries none - which reads as "nothing to do", the same answer those
    /// sessions got before.
    /// </summary>
    public static bool MustChangePassword(this ClaimsPrincipal user) =>
        string.Equals(user.FindFirstValue(TokenIssuer.MustChangePasswordClaim), "true",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The display name, falling back to the username.</summary>
    public static string DisplayName(this ClaimsPrincipal user)
    {
        var full = user.FindFirstValue("fullName");
        return string.IsNullOrWhiteSpace(full) ? user.Username() : full;
    }

    /// <summary>
    /// The stored role key — see <see cref="Roles"/>. Normalised, so a token
    /// minted before the super administrator was folded into the clinic
    /// administrator still answers as the administrator it was.
    /// </summary>
    public static string Role(this ClaimsPrincipal user) =>
        Roles.Normalise(user.FindFirstValue(ClaimTypes.Role));

    public static bool Is(this ClaimsPrincipal user, string role) =>
        string.Equals(user.Role(), role, StringComparison.Ordinal);

    public static bool IsAdministrator(this ClaimsPrincipal user) => user.Is(Roles.Admin);
    public static bool IsSecretary(this ClaimsPrincipal user) => user.Is(Roles.Secretary);
}
