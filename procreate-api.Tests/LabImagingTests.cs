using ProCreateApi.Models;

namespace ProCreateApi.Tests;

/// <summary>
/// Which studies file images, and what an image may be. Both ends check this,
/// so the rule lives in one place and is asserted here rather than twice.
/// </summary>
public class LabImagingTests
{
    [Theory]
    [InlineData(Departments.Imaging)]
    [InlineData(Departments.Ultrasound)]
    [InlineData(Departments.HeartStation)]
    public void Every_study_in_an_imaging_department_takes_images(string department)
    {
        Assert.True(LabImaging.Allows(department, "Anything", "ANY"));
    }

    [Theory]
    [InlineData("IUI")]
    [InlineData("Semen Analysis")]
    [InlineData("semen analysis")]
    public void Named_laboratory_studies_take_images(string testName)
    {
        Assert.True(LabImaging.Allows(Departments.Laboratory, testName, "X"));
    }

    [Fact]
    public void An_ordinary_laboratory_test_does_not()
    {
        Assert.False(LabImaging.Allows(Departments.Laboratory, "Hemoglobin", "HGB"));
    }

    [Theory]
    [InlineData("image/jpeg", "scan.jpg")]
    [InlineData("image/jpg", "scan.jpeg")]
    [InlineData("image/png", "scan.png")]
    [InlineData("application/octet-stream", "scan.JPG")]
    public void JPG_and_PNG_are_accepted(string contentType, string fileName)
    {
        Assert.True(LabImaging.IsAcceptedImage(contentType, fileName));
    }

    [Theory]
    [InlineData("image/gif", "animation.gif")]
    [InlineData("application/pdf", "report.pdf")]
    [InlineData("text/plain", "notes.txt")]
    [InlineData("application/octet-stream", "payload.exe")]
    public void Anything_else_is_refused(string contentType, string fileName)
    {
        Assert.False(LabImaging.IsAcceptedImage(contentType, fileName));
    }

    [Fact]
    public void Jpg_is_stored_under_its_proper_type()
    {
        Assert.Equal("image/jpeg", LabImaging.NormaliseContentType("image/jpg", "scan.jpg"));
        Assert.Equal("image/png",
            LabImaging.NormaliseContentType("application/octet-stream", "scan.png"));
        Assert.Equal(string.Empty, LabImaging.NormaliseContentType("application/pdf", "report.pdf"));
    }

    [Fact]
    public void There_is_a_size_limit()
    {
        Assert.Equal(10L * 1024 * 1024, LabImaging.MaxBytes);
    }
}
