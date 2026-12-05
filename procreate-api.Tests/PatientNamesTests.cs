using ProCreateApi.Models;

namespace ProCreateApi.Tests;

/// <summary>
/// Diagnostics lists patients surname-first. The point of a single formatter
/// is that nothing downstream has to take the label apart again.
/// </summary>
public class PatientNamesTests
{
    [Fact]
    public void A_patient_reads_surname_first()
    {
        Assert.Equal("Dela Cruz, Juan", PatientNames.Listing("Dela Cruz", "Juan"));
    }

    [Fact]
    public void A_compound_surname_stays_whole()
    {
        var listing = PatientNames.Listing("Dela Cruz", "Juan");

        // Everything before the comma is the surname, however many words it is.
        Assert.Equal("Dela Cruz", listing[..listing.IndexOf(',')]);
    }

    [Fact]
    public void A_missing_part_leaves_no_stray_comma()
    {
        Assert.Equal("Juan", PatientNames.Listing("", "Juan"));
        Assert.Equal("Dela Cruz", PatientNames.Listing("Dela Cruz", ""));
        Assert.Equal(string.Empty, PatientNames.Listing("", ""));
    }

    [Fact]
    public void Spoken_order_is_still_available_for_prose()
    {
        Assert.Equal("Juan Dela Cruz", PatientNames.Spoken("Juan", "Dela Cruz"));
    }

    [Fact]
    public void A_patient_record_formats_the_same_way()
    {
        var patient = new Patient { FirstName = "Maria", LastName = "Santos" };

        Assert.Equal("Santos, Maria", PatientNames.Listing(patient));
    }
}
