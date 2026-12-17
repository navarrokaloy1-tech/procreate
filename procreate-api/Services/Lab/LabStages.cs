using ProCreateApi.Models;

namespace ProCreateApi.Services.Lab;

/// <summary>
/// The stage labels the diagnostic consoles show, and how they map onto the
/// four statuses an order is actually stored in.
///
/// One copy, because three screens read it: the Diagnostics list, the reading
/// page, and the patient chart's history card. Duplicated, a department's flow
/// would drift between the tab you filtered by and the badge on the row.
///
/// The mapping is per department on purpose. The laboratory has no reading
/// step: a med-tech collects the specimen, encodes the result and the order
/// stays In Progress until somebody releases it. Imaging and Heart Station do -
/// a study is performed, then read by a physician - so a saved reading there
/// moves the order to For Reading as it always has. The stored status is the
/// same either way ("Resulted"); only what staff are shown differs, so nothing
/// about completion, cancellation or release changes with it.
/// </summary>
public static class LabStages
{
    // --- Stage labels (what staff see) ---
    public const string Pending = "Pending";
    public const string InProgress = "In Progress";
    public const string ForReading = "For Reading";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
    public const string AllOrders = "All Orders";

    // --- Stored statuses (what the row holds) ---

    /// <summary>
    /// A study raised from a booking the patient has not come in for. It is
    /// its own label as well as its own status: a sonologist glancing at the
    /// Pending tab has to be able to tell the patient who is at the desk from
    /// the one due on Thursday. See <see cref="LabOrder.BookedStatus"/>.
    /// </summary>
    public const string Booked = "Booked";

    public const string Ordered = "Ordered";
    public const string Collected = "Collected";
    public const string Resulted = "Resulted";
    public const string Released = "Released";

    /// <summary>
    /// Whether this department reads a study after it is encoded. False for
    /// the laboratory alone.
    /// </summary>
    public static bool HasReadingStage(string? department) =>
        !string.Equals(department, Departments.Laboratory, StringComparison.OrdinalIgnoreCase);

    /// <summary>The stage label for a stored status, in this department's flow.</summary>
    public static string For(string status, string? department) => status switch
    {
        // Booked reads as itself: it is waiting like a Pending order, but
        // nobody should start it until the patient is here.
        Booked => Booked,
        Ordered => Pending,
        Collected => InProgress,
        // The laboratory's encoded-but-unreleased work is still in progress.
        Resulted => HasReadingStage(department) ? ForReading : InProgress,
        Released => Completed,
        _ => status
    };

    /// <summary>
    /// The stored statuses a stage filter covers. With no department named the
    /// filter spans every console, so In Progress has to take both of the
    /// statuses that can read as In Progress somewhere.
    /// </summary>
    public static string[] StatusesFor(string stage, string? department)
    {
        var laboratory = department is not null && !HasReadingStage(department);
        var everyDepartment = string.IsNullOrWhiteSpace(department);

        return stage switch
        {
            // Both kinds of waiting work sit on the Pending tab, so a
            // department sees its whole queue in one place.
            Pending => new[] { Ordered, Booked },
            InProgress when laboratory || everyDepartment => new[] { Collected, Resulted },
            InProgress => new[] { Collected },
            // Asked of the laboratory this matches nothing, which is right:
            // the laboratory has no orders waiting to be read.
            ForReading when laboratory => Array.Empty<string>(),
            ForReading => new[] { Resulted },
            Completed => new[] { Released },
            _ => new[] { stage }
        };
    }

    /// <summary>
    /// The stage filters this department offers, in the order the console shows
    /// them: the working stages first and All Orders last, so the tab strip
    /// reads as a flow rather than starting with an escape hatch.
    /// </summary>
    public static string[] FiltersFor(string? department) =>
        HasReadingStage(department)
            ? new[] { Pending, InProgress, ForReading, Completed, Cancelled, AllOrders }
            : new[] { Pending, InProgress, Completed, Cancelled, AllOrders };

    /// <summary>The filter a console opens on.</summary>
    public const string DefaultFilter = InProgress;
}
