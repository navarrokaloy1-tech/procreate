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
    /// <summary>Above the clinic administrator: the only role that may delete clinical notes.</summary>
    public const string SuperAdmin = "SuperAdmin";

    public const string Admin = "Admin";
    public const string Doctor = "Doctor";

    /// <summary>The front desk. The only role that may edit a patient's personal information.</summary>
    public const string Secretary = "Secretary";

    public const string Staff = "Staff";
    public const string Cashier = "Cashier";

    /// <summary>
    /// Administrative access. A super administrator can do everything a clinic
    /// administrator can, so every existing Admin-only endpoint takes both.
    /// </summary>
    public const string Administrative = SuperAdmin + "," + Admin;

    /// <summary>
    /// Roles the console understands, in the order the account screen lists
    /// them. A role outside this set would leave its holder with no nav.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>
        {
            [SuperAdmin] = "Super Admin",
            [Admin] = "Clinic Administrator",
            [Doctor] = "Doctor",
            [Secretary] = "Secretary",
            [Staff] = "Staff",
            [Cashier] = "Cashier"
        };

    public static bool IsKnown(string? role) => role is not null && Labels.ContainsKey(role);

    public static string Label(string role) =>
        Labels.TryGetValue(role, out var label) ? label : role;
}
