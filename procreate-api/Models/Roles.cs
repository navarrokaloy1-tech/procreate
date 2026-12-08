namespace ProCreateApi.Models;

/// <summary>
/// The built-in staff roles, exactly as they are stored on <see cref="User.Role"/>
/// and minted into the JWT role claim.
///
/// Kept here rather than as loose strings in each controller so the API, the
/// account screen and the authorisation attributes cannot drift apart. The
/// values are the stored keys (no spaces, so they survive the comma-separated
/// role lists <c>[Authorize(Roles = ...)]</c> takes); <see cref="Labels"/> holds
/// what a person is shown.
/// </summary>
public static class Roles
{
    /// <summary>
    /// The clinic administrator, and the clinic's highest authority: the only
    /// role that may delete a clinical note.
    /// </summary>
    public const string Admin = "Admin";

    public const string Doctor = "Doctor";

    /// <summary>The front desk. The only role that may edit a patient's personal information.</summary>
    public const string Secretary = "Secretary";

    public const string Staff = "Staff";
    public const string Cashier = "Cashier";

    /// <summary>
    /// Retired. A separate super administrator sat above the clinic
    /// administrator for a while, differing from it in one power alone, which
    /// is no distinction worth making somebody choose between. Kept as a
    /// constant so an account stored under the old key still signs in as the
    /// administrator it was meant to be — see <see cref="Normalise"/>.
    /// </summary>
    public const string RetiredSuperAdmin = "SuperAdmin";

    /// <summary>
    /// Administrative access. One role now, but the name is what the
    /// <c>[Authorize]</c> attributes read, and it says what is meant.
    /// </summary>
    public const string Administrative = Admin;

    /// <summary>
    /// Roles the console understands, in the order the account screen lists
    /// them. A role outside this set would leave its holder with no nav.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>
        {
            [Admin] = "Clinic Administrator",
            [Doctor] = "Doctor",
            [Secretary] = "Secretary",
            [Staff] = "Staff",
            [Cashier] = "Cashier"
        };

    /// <summary>
    /// The role a stored key means today. Only the retired super
    /// administrator moves, onto the clinic administrator it was folded into;
    /// everything else is itself. Applied where a stored role becomes a
    /// decision, so no account is stranded by the merge.
    /// </summary>
    public static string Normalise(string? role) =>
        string.Equals(role, RetiredSuperAdmin, StringComparison.OrdinalIgnoreCase)
            ? Admin
            : role ?? string.Empty;

    public static bool IsKnown(string? role) => Labels.ContainsKey(Normalise(role));

    public static string Label(string role) =>
        Labels.TryGetValue(Normalise(role), out var label) ? label : role;
}
