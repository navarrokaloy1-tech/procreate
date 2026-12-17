using ProCreateApi.Models;
using ProCreateApi.Services.Lab;

namespace ProCreateApi.Tests;

/// <summary>
/// The laboratory has no reading step; imaging and the heart station do. One
/// stored status, two flows - so these pin down what each console is told
/// about an order that has been encoded but not released.
/// </summary>
public class LabStagesTests
{
    [Fact]
    public void Laboratory_has_no_For_Reading_tab()
    {
        var filters = LabStages.FiltersFor(Departments.Laboratory);

        Assert.DoesNotContain(LabStages.ForReading, filters);
    }

    [Theory]
    [InlineData(Departments.Imaging)]
    [InlineData(Departments.HeartStation)]
    public void Imaging_and_heart_station_keep_For_Reading(string department)
    {
        Assert.Contains(LabStages.ForReading, LabStages.FiltersFor(department));
    }

    [Theory]
    [InlineData(Departments.Laboratory)]
    [InlineData(Departments.Imaging)]
    [InlineData(Departments.HeartStation)]
    [InlineData(null)]
    public void All_Orders_comes_last(string? department)
    {
        var filters = LabStages.FiltersFor(department);

        Assert.Equal(LabStages.AllOrders, filters[^1]);
        Assert.Equal(LabStages.Cancelled, filters[^2]);
    }

    [Fact]
    public void The_console_opens_on_In_Progress()
    {
        Assert.Equal(LabStages.InProgress, LabStages.DefaultFilter);
    }

    [Fact]
    public void Collecting_a_specimen_moves_the_order_to_In_Progress()
    {
        Assert.Equal(LabStages.InProgress,
            LabStages.For(LabStages.Collected, Departments.Laboratory));
    }

    [Fact]
    public void A_saved_laboratory_reading_stays_In_Progress()
    {
        Assert.Equal(LabStages.InProgress,
            LabStages.For(LabStages.Resulted, Departments.Laboratory));
    }

    [Theory]
    [InlineData(Departments.Imaging)]
    [InlineData(Departments.HeartStation)]
    [InlineData(Departments.Ultrasound)]
    public void A_saved_reading_elsewhere_goes_For_Reading(string department)
    {
        Assert.Equal(LabStages.ForReading,
            LabStages.For(LabStages.Resulted, department));
    }

    [Fact]
    public void Only_release_completes_an_order()
    {
        foreach (var department in new[]
                 { Departments.Laboratory, Departments.Imaging, Departments.HeartStation })
        {
            Assert.Equal(LabStages.Completed, LabStages.For(LabStages.Released, department));

            // Nothing short of Released reads as Completed.
            Assert.NotEqual(LabStages.Completed, LabStages.For(LabStages.Resulted, department));
            Assert.NotEqual(LabStages.Completed, LabStages.For(LabStages.Collected, department));
        }
    }

    [Fact]
    public void In_Progress_in_the_laboratory_covers_encoded_work()
    {
        var statuses = LabStages.StatusesFor(LabStages.InProgress, Departments.Laboratory);

        Assert.Contains(LabStages.Collected, statuses);
        Assert.Contains(LabStages.Resulted, statuses);
    }

    [Fact]
    public void In_Progress_elsewhere_stops_at_collected()
    {
        var statuses = LabStages.StatusesFor(LabStages.InProgress, Departments.Imaging);

        Assert.Equal(new[] { LabStages.Collected }, statuses);
    }

    [Fact]
    public void For_Reading_matches_nothing_in_the_laboratory()
    {
        Assert.Empty(LabStages.StatusesFor(LabStages.ForReading, Departments.Laboratory));
        Assert.Equal(new[] { LabStages.Resulted },
            LabStages.StatusesFor(LabStages.ForReading, Departments.Imaging));
    }

    // --- Studies that are only booked -----------------------------------

    [Fact]
    public void A_booked_study_waits_on_the_pending_tab()
    {
        var statuses = LabStages.StatusesFor(LabStages.Pending, Departments.Imaging);

        // A department wants its whole queue in one place, whether the
        // patient is at the desk now or due on Thursday.
        Assert.Contains(LabStages.Ordered, statuses);
        Assert.Contains(LabStages.Booked, statuses);
    }

    [Fact]
    public void A_booked_study_still_reads_as_booked()
    {
        // Sharing the tab must not mean sharing the badge: nobody should
        // start a scan whose patient has not arrived.
        Assert.Equal(LabStages.Booked, LabStages.For(LabStages.Booked, Departments.Imaging));
        Assert.Equal(LabStages.Pending, LabStages.For(LabStages.Ordered, Departments.Imaging));
    }

    [Fact]
    public void The_booked_label_matches_the_status_the_order_holds()
    {
        Assert.Equal(LabOrder.BookedStatus, LabStages.Booked);
    }
}
