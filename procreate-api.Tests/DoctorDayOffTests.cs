using ProCreateApi.Models;

namespace ProCreateApi.Tests;

/// <summary>
/// A block is either the whole date or a window of one. These cover the
/// arithmetic the diary rests on: what a block covers, and when two of them
/// are in one another's way.
/// </summary>
public class DoctorDayOffTests
{
    private static DoctorDayOff Window(string start, string end) =>
        new() { IsAllDay = false, StartTime = start, EndTime = end };

    [Fact]
    public void A_whole_day_block_covers_every_time()
    {
        var block = new DoctorDayOff { IsAllDay = true };

        Assert.True(block.Covers("00:00"));
        Assert.True(block.Covers("13:30"));
        Assert.True(block.Covers("23:59"));
    }

    [Fact]
    public void A_new_block_is_a_whole_day_unless_told_otherwise()
    {
        // Every row written before part-days existed has to keep meaning
        // what it meant: the whole date.
        Assert.True(new DoctorDayOff().IsAllDay);
    }

    [Fact]
    public void A_window_covers_only_its_own_hours()
    {
        var block = Window("09:00", "11:00");

        Assert.False(block.Covers("08:59"));
        Assert.True(block.Covers("09:00"));
        Assert.True(block.Covers("10:30"));
        Assert.False(block.Covers("11:30"));
    }

    [Fact]
    public void The_end_time_itself_stays_bookable()
    {
        // Half-open, so two blocks can meet without swallowing the slot
        // where they touch.
        Assert.False(Window("09:00", "11:00").Covers("11:00"));
        Assert.True(Window("11:00", "13:00").Covers("11:00"));
    }

    [Fact]
    public void Blocks_that_merely_touch_do_not_overlap()
    {
        Assert.False(Window("09:00", "11:00").Overlaps(false, "11:00", "13:00"));
    }

    [Fact]
    public void Blocks_that_share_an_hour_do_overlap()
    {
        Assert.True(Window("09:00", "11:00").Overlaps(false, "10:00", "12:00"));
        Assert.True(Window("09:00", "12:00").Overlaps(false, "10:00", "11:00"));
    }

    [Fact]
    public void A_whole_day_block_is_in_the_way_of_anything()
    {
        Assert.True(new DoctorDayOff { IsAllDay = true }.Overlaps(false, "09:00", "11:00"));
        Assert.True(Window("09:00", "11:00").Overlaps(true, "", ""));
    }

    [Fact]
    public void A_window_reads_back_in_clinic_time()
    {
        Assert.Equal("9:00 AM - 11:30 AM", Window("09:00", "11:30").Window());
        Assert.Equal("all day", new DoctorDayOff { IsAllDay = true }.Window());
    }

    [Theory]
    [InlineData("9:5", "09:05")]
    [InlineData("09:05", "09:05")]
    [InlineData("23:59", "23:59")]
    [InlineData("nonsense", "")]
    [InlineData("", "")]
    [InlineData("25:00", "")]
    public void Clock_times_are_normalised_before_they_are_stored(string input, string expected)
    {
        Assert.Equal(expected, ClockTime.Normalise(input));
    }
}
