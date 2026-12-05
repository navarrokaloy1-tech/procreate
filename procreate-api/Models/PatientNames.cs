namespace ProCreateApi.Models;

/// <summary>
/// How a patient's name is written, in one place.
///
/// Lists and pickers show "Dela Cruz, Juan": a clinic looks people up by
/// surname, and a compound Filipino surname is the common case rather than the
/// exception. The sort that goes with it has to run on
/// <see cref="Patient.LastName"/> and <see cref="Patient.FirstName"/> - never
/// on the formatted label, and never by splitting a full name on spaces, which
/// would file "Dela Cruz" under C.
/// </summary>
public static class PatientNames
{
    /// <summary>"Dela Cruz, Juan" - the listing form. Falls back gracefully.</summary>
    public static string Listing(string? lastName, string? firstName)
    {
        var last = (lastName ?? string.Empty).Trim();
        var first = (firstName ?? string.Empty).Trim();

        if (last.Length == 0) return first;
        if (first.Length == 0) return last;
        return $"{last}, {first}";
    }

    public static string Listing(Patient patient) => Listing(patient.LastName, patient.FirstName);

    /// <summary>"Juan Dela Cruz" - the spoken form, for letters and headings.</summary>
    public static string Spoken(string? firstName, string? lastName) =>
        string.Join(' ', new[] { firstName, lastName }
            .Select(part => (part ?? string.Empty).Trim())
            .Where(part => part.Length > 0));

    public static string Spoken(Patient patient) => Spoken(patient.FirstName, patient.LastName);
}
