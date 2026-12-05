using System.Security.Claims;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Audit;
using ProCreateApi.Services.Scheduling;

namespace ProCreateApi.Tests;

/// <summary>
/// A clinic in memory: a real schema on SQLite, the same provider the app
/// runs on locally, so the tests exercise the queries rather than a
/// substitute for them.
///
/// Controllers are built by hand and handed a signed-in account, because the
/// rules under test are answered from the token - "may this doctor edit that
/// note" has no meaning without one, and a test that skipped it would prove
/// only that the happy path still compiles.
/// </summary>
public sealed class TestClinic : IDisposable
{
    private readonly SqliteConnection _connection;

    public AppDbContext Db { get; }

    public TestClinic()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        Db = new AppDbContext(options);
        Db.Database.EnsureCreated();
    }

    public AuditTrail Audit() => new(Db);

    public DoctorAvailability Availability() => new(Db);

    /// <summary>A signed-in account, as the token would present it.</summary>
    public static ClaimsPrincipal Account(int id, string username, string role) =>
        new(new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, id.ToString()),
            new Claim(ClaimTypes.Name, username),
            new Claim(ClaimTypes.Role, role),
            new Claim("fullName", username)
        }, "TestAuth"));

    /// <summary>Puts an account behind a controller, the way the pipeline does.</summary>
    public static T As<T>(T controller, ClaimsPrincipal who) where T : ControllerBase
    {
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = who }
        };
        return controller;
    }

    // --- Fixtures -------------------------------------------------------

    public Patient AddPatient(string firstName, string lastName, string code = "")
    {
        var patient = new Patient
        {
            FirstName = firstName,
            LastName = lastName,
            PatientCode = code.Length > 0 ? code : $"P{Guid.NewGuid().ToString()[..6]}",
            DateOfBirth = new DateTime(1990, 1, 1),
            Gender = "Female"
        };
        Db.Patients.Add(patient);
        Db.SaveChanges();
        return patient;
    }

    public Doctor AddDoctor(string firstName = "Ana", string lastName = "Reyes")
    {
        var doctor = new Doctor
        {
            FirstName = firstName,
            LastName = lastName,
            DoctorCode = $"D{Guid.NewGuid().ToString()[..6]}"
        };
        Db.Doctors.Add(doctor);
        Db.SaveChanges();
        return doctor;
    }

    public User AddUser(string username, string role)
    {
        var user = new User
        {
            Username = username,
            Role = role,
            FullName = username,
            PasswordHash = "not-a-real-hash"
        };
        Db.Users.Add(user);
        Db.SaveChanges();
        return user;
    }

    public SoapNote AddSoapNote(int patientId, int authorId, string authorName,
        DateTime? createdAt = null)
    {
        var when = createdAt ?? DateTime.UtcNow;
        var note = new SoapNote
        {
            PatientId = patientId,
            ChiefComplaint = "Headache",
            Plan = "Rest",
            CreatedBy = authorName,
            CreatedByUserId = authorId,
            NoteDate = when,
            CreatedAt = when,
            UpdatedAt = when
        };
        Db.SoapNotes.Add(note);
        Db.SaveChanges();
        return note;
    }

    /// <summary>An order on a test in the named department, ready to work on.</summary>
    public LabOrder AddOrder(Patient patient, string department, string testName,
        string status = "Ordered", string testCode = "")
    {
        var category = Db.TestCategories
            .FirstOrDefault(c => c.Name == $"Test-{department}");

        if (category is null)
        {
            category = new TestCategory { Name = $"Test-{department}", Department = department };
            Db.TestCategories.Add(category);
            Db.SaveChanges();
        }

        var test = new LabTest
        {
            CategoryId = category.Id,
            Name = testName,
            Code = testCode.Length > 0 ? testCode : testName[..Math.Min(4, testName.Length)].ToUpperInvariant()
        };
        Db.LabTests.Add(test);
        Db.SaveChanges();

        var visit = new Visit
        {
            PatientId = patient.Id,
            VisitCode = $"V{Guid.NewGuid().ToString()[..6]}"
        };
        Db.Visits.Add(visit);
        Db.SaveChanges();

        var order = new LabOrder
        {
            VisitId = visit.Id,
            LabTestId = test.Id,
            Status = status
        };
        Db.LabOrders.Add(order);
        Db.SaveChanges();
        return order;
    }

    public void Dispose()
    {
        Db.Dispose();
        _connection.Dispose();
    }
}

/// <summary>Reads a property off the anonymous payloads the controllers return.</summary>
public static class Payload
{
    public static object? Value(object source, string property)
    {
        var info = source.GetType().GetProperty(property);
        Assert.NotNull(info);
        return info!.GetValue(source);
    }

    public static T Value<T>(object source, string property) =>
        (T)Value(source, property)!;

    /// <summary>The body of an Ok(...) / BadRequest(...) / Conflict(...) result.</summary>
    public static object Body(IActionResult result)
    {
        var objectResult = Assert.IsAssignableFrom<ObjectResult>(result);
        Assert.NotNull(objectResult.Value);
        return objectResult.Value!;
    }

    public static int StatusOf(IActionResult result) => result switch
    {
        ObjectResult o => o.StatusCode ?? 200,
        // NoContentResult, NotFoundResult and the rest are all of this shape.
        StatusCodeResult s => s.StatusCode,
        _ => 0
    };
}

/// <summary>A content root for the PDF service, which only wants a path.</summary>
public sealed class FakeEnvironment : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "procreate-api.Tests";
    public IFileProvider ContentRootFileProvider { get; set; } =
        new NullFileProvider();
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public string EnvironmentName { get; set; } = "Test";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = AppContext.BaseDirectory;
}
