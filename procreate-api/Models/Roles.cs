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

    /// <summary>
    /// The lab bench and imaging. Stored as "Staff" because that is what
    /// every existing account, token and authorize attribute already says;
    /// only what people are shown is "Med Tech". Renaming the key would
    /// strand every account held under the old one.
    /// </summary>
    public const string Staff = "Staff";

    /// <summary>
    /// Retired. A separate super administrator sat above the clinic
    /// administrator for a while, differing from it in one power alone, which
    /// is no distinction worth making somebody choose between. Kept as a
    /// constant so an account stored under the old key still signs in as the
    /// administrator it was meant to be — see <see cref="Normalise"/>.
    /// </summary>
    public const string RetiredSuperAdmin = "SuperAdmin";

    /// <summary>
    /// Retired, and folded into <see cref="Secretary"/>. Registering a
    /// patient's services and taking what they owe turned out to be the front
    /// desk's work in practice, done by the same person at the same counter,
    /// so the two roles are one and it is called Secretary. Kept as a constant
    /// so an account stored under the old key still signs in — see
    /// <see cref="Normalise"/> — and so the few places that have to recognise
    /// the old value can name it instead of spelling it out.
    /// </summary>
    public const string RetiredCashier = "Cashier";

    /// <summary>
    /// Administrative access. One role now, but the name is what the
    /// <c>[Authorize]</c> attributes read, and it says what is meant.
    /// </summary>
    public const string Administrative = Admin;

    /// <summary>
    /// Roles that may run the calendar: book an appointment, move it, change
    /// its status or take it off the day. A med tech reads the calendar -
    /// they need to know who is coming and what for - but does not run it,
    /// so <see cref="Staff"/> is deliberately not here. Arriving for a
    /// procedure is recorded from the Diagnostics board instead, where the
    /// person doing the study presses Start Study.
    /// </summary>
    public const string Schedulers = Admin + "," + Doctor + "," + Secretary;

    /// <summary>
    /// Roles that may change what the clinic holds in stock: add an item,
    /// correct a count, receive a delivery, retire a line. Everybody else who
    /// can open Inventory reads it, so a shelf is only ever written to by one
    /// pair of hands and the ledger stays worth reading.
    /// </summary>
    public const string StockKeepers = Admin;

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
            [Staff] = "Med Tech"
        };

    /// <summary>
    /// The role a stored key means today. The two retired keys move onto the
    /// roles they were folded into — the super administrator onto the clinic
    /// administrator, the cashier onto the secretary; everything else is
    /// itself. Applied where a stored role becomes a decision, so no account
    /// is stranded by a merge.
    /// </summary>
    public static string Normalise(string? role) =>
        string.Equals(role, RetiredSuperAdmin, StringComparison.OrdinalIgnoreCase) ? Admin
        : string.Equals(role, RetiredCashier, StringComparison.OrdinalIgnoreCase) ? Secretary
        : role ?? string.Empty;

    public static bool IsKnown(string? role) => Labels.ContainsKey(Normalise(role));

    public static string Label(string role) =>
        Labels.TryGetValue(Normalise(role), out var label) ? label : role;
}
