namespace ProCreateApi.Services.Search;

/// <summary>
/// Shared pieces of the list-screen search boxes.
///
/// Every search goes through LIKE rather than Contains: Contains compiles to
/// SQLite's instr, which is case-sensitive, so "dela cruz" would miss "Dela
/// Cruz". Queries are also split into words that must each match something,
/// which is what makes a complete name match when no single column holds it —
/// "Juan Dela Cruz" spans FirstName and LastName, and the pickers display
/// "LastName, FirstName".
///
/// LIKE is not the whole answer, though, because it does not mean the same
/// thing on both databases this runs on. SQLite ignores case in LIKE and
/// PostgreSQL does not, so a search that worked all through development found
/// nothing in the clinic: typing "urinalysis" missed a service called
/// "Urinalysis", and the screen said there was none. Both sides of the
/// comparison are therefore folded to lower case — <see cref="Pattern"/> does
/// the term, and every column it is matched against must be written
/// <c>Column.ToLower()</c>, which both databases answer with their own
/// <c>lower()</c>. Any new search column has to do the same; a column left
/// in its own case simply stops matching once the clinic is on PostgreSQL,
/// and nothing locally will show it.
/// </summary>
public static class SearchTerms
{
    /// <summary>Passed to EF.Functions.Like so the escapes below are honoured.</summary>
    public const string Escape = "\\";

    public static string[] Tokenize(string search) =>
        search.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// A contains-pattern, lower-cased to match a lower-cased column. Wildcards
    /// typed by the user are escaped so a literal "%" matches itself instead of
    /// everything.
    /// </summary>
    public static string Pattern(string token) =>
        "%" + token.ToLowerInvariant()
            .Replace(Escape, Escape + Escape)
            .Replace("%", Escape + "%")
            .Replace("_", Escape + "_") + "%";
}
