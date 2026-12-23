namespace ProCreateApi.Models;

public class Patient
{
    public int Id { get; set; }
    public string PatientCode { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string MiddleName { get; set; } = string.Empty;
    public DateTime DateOfBirth { get; set; }
    public string Gender { get; set; } = string.Empty;
    public string ContactNumber { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string BloodType { get; set; } = string.Empty;
    public string EmergencyContactName { get; set; } = string.Empty;
    public string EmergencyContactNumber { get; set; } = string.Empty;
    public string? CivilStatus { get; set; }
    public string? Nationality { get; set; }
    public string? Occupation { get; set; }
    public string? Suffix { get; set; }
    public string? Landline { get; set; }

    // Structured address. Address holds the street line; Region/City store the
    // display name rather than a code so the record stays readable on its own.
    public string? Country { get; set; }
    public string? Region { get; set; }
    public string? Province { get; set; }
    public string? City { get; set; }
    public string? ZipCode { get; set; }
    public string? EmergencyContactRelationship { get; set; }
    public string? EmergencyContactNotes { get; set; }
    public string? PhotoUrl { get; set; }

    // Insurance / statutory discount identifiers. Senior citizen and PWD IDs
    // both entitle the holder to a 20% discount at billing time.
    public string? PhilHealthNumber { get; set; }
    public string? SeniorCitizenId { get; set; }
    public string? PwdId { get; set; }
    public string? HmoProvider { get; set; }
    public string? HmoAccountNumber { get; set; }

    // How the patient came to the clinic. ReferralSource is one of
    // Doctor / Another Patient / Social Media / Walk-in; ReferralDetail holds
    // the referring doctor's or patient's name when the source calls for it.
    public string? ReferralSource { get; set; }
    public string? ReferralDetail { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<Visit> Visits { get; set; } = new();
    // LIS integration fields
    public DateTime? LisRegisteredAt { get; set; }  // when ADT^A01 was last sent

    // ----------------------------------------------------------
    // Portal sign-in. Separate from User, which is staff: a patient signs in
    // to see their own record and nothing else.
    // ----------------------------------------------------------

    /// <summary>Blank until the patient sets one, so an account is optional.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>
    /// Secret printed as the QR on the patient card. Deliberately NOT the
    /// patient code: codes run in sequence, so a card carrying one could be
    /// guessed by counting. Rotated whenever a replacement card is issued.
    /// </summary>
    public string CardToken { get; set; } = string.Empty;

    public DateTime? LastLoginAt { get; set; }

    /// <summary>Whether the patient can sign in at all.</summary>
    public bool PortalEnabled { get; set; }
}

public class Visit
{
    public int Id { get; set; }
    public string VisitCode { get; set; } = string.Empty;
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public DateTime VisitDate { get; set; } = DateTime.UtcNow;
    public string ReferringPhysician { get; set; } = string.Empty;
    /// <summary>
    /// Set when the referring physician is a registered doctor, so referrals
    /// can be counted per doctor. The free-text name above is kept for walk-in
    /// referrals and for what was typed at the time.
    /// </summary>
    public int? ReferringDoctorId { get; set; }
    public Doctor? ReferringDoctor { get; set; }
    public string Purpose { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";
    public decimal TotalAmount { get; set; }
    public decimal AmountPaid { get; set; }

    /// <summary>
    /// Money collected on this visit that no live test is carrying - paid in
    /// advance of the tests being ordered, or left over when a test that had
    /// been paid for was cancelled. It is spent on the next test ordered
    /// before any new money is asked for, so a cancellation does not quietly
    /// become a second charge.
    /// </summary>
    public decimal UnallocatedCredit { get; set; }

    public string PaymentStatus { get; set; } = "Unpaid";
    public string PaymentMethod { get; set; } = string.Empty;
    public List<LabOrder> LabOrders { get; set; } = new();

    /// <summary>
    /// What the patient owes for that is not a test: the consultation itself,
    /// a procedure fee, anything else off the services list. A visit's total
    /// used to be the sum of its tests alone, so a consultation was free of
    /// charge as far as the system was concerned and the cashier had nothing
    /// to take payment against.
    /// </summary>
    public List<VisitCharge> Charges { get; set; } = new();

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One billable line on a visit that is not a lab order - a consultation fee,
/// a procedure, a vaccination, anything on the services list.
///
/// It carries the same two figures a test does, what it was charged at and
/// what has been collected against it, so the cashier's screen and the
/// payment gate can treat a consultation and a CBC the same way.
/// </summary>
public class VisitCharge : IChargeLine
{
    public int Id { get; set; }

    public int VisitId { get; set; }
    public Visit Visit { get; set; } = null!;

    /// <summary>The catalogue service this came from, when it came from one.</summary>
    public int? ProductId { get; set; }
    public Product? Product { get; set; }

    /// <summary>
    /// What the line says on the receipt, snapshotted when it was added. The
    /// service may be renamed or retired later; a receipt written last month
    /// has to go on reading the way it was handed over.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>What it was charged at when it was added. A snapshot, like a test's.</summary>
    public decimal ChargedAmount { get; set; }

    /// <summary>What has been collected against this line.</summary>
    public decimal AmountPaid { get; set; }

    public DateTime? CancelledAt { get; set; }
    public string CancelledBy { get; set; } = string.Empty;
    public string CancelReason { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string CreatedBy { get; set; } = string.Empty;

    bool IChargeLine.IsCancelled => CancelledAt is not null;

    // A service is owed for the moment it is raised: unlike a study, there is
    // no booking step to wait through.
    bool IChargeLine.IsBillable => CancelledAt is null;

    string IChargeLine.LineDescription => Description;
    string IChargeLine.Kind => ChargeKinds.Service;
}

/// <summary>
/// The two kinds of thing a patient can be charged for on one visit: a test
/// the lab performs, and a service the clinic bills for directly. The cashier
/// screen, the allocator and a receipt line all have to name which is which.
/// </summary>
public static class ChargeKinds
{
    public const string Test = "test";
    public const string Service = "service";
}

/// <summary>
/// What the money machinery needs of a charge, whichever kind it is. Both
/// <see cref="LabOrder"/> and <see cref="VisitCharge"/> implement it, so the
/// allocator, the totals and the cashier's screen are written once rather
/// than once per kind.
/// </summary>
public interface IChargeLine
{
    int Id { get; }
    decimal ChargedAmount { get; }
    decimal AmountPaid { get; set; }
    bool IsCancelled { get; }

    /// <summary>
    /// Whether the clinic is owed for this line yet. A cancelled line never
    /// is; nor is a study that is only booked, because the patient has not
    /// had it. Everything that totals, allocates or settles money reads this
    /// rather than <see cref="IsCancelled"/>, so a booking can sit on the
    /// diagnostic board without appearing on anybody's bill.
    /// </summary>
    bool IsBillable { get; }

    string LineDescription { get; }

    /// <summary>See <see cref="ChargeKinds"/>.</summary>
    string Kind { get; }
}

public class TestCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// The service line that performs the test, and the tab the order appears
    /// under on the Laboratory console: Laboratory | Imaging | Heart Station.
    /// See <see cref="Departments"/>.
    /// </summary>
    public string Department { get; set; } = Departments.Laboratory;

    public List<LabTest> Tests { get; set; } = new();
}

/// <summary>The diagnostic service lines, in console tab order.</summary>
public static class Departments
{
    public const string Laboratory = "Laboratory";
    public const string Imaging = "Imaging";
    /// <summary>Retired tab: Ultrasound studies are now part of Imaging. Kept as
    /// a constant for older data and code paths that still reference it.</summary>
    public const string Ultrasound = "Ultrasound";
    public const string HeartStation = "Heart Station";

    // Ultrasound was merged into Imaging, so it is no longer its own tab.
    public static readonly string[] All = { Laboratory, Imaging, HeartStation };
}

public class LabTest
{
    public int Id { get; set; }
    public int CategoryId { get; set; }
    public TestCategory Category { get; set; } = null!;
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Specimen { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public int TurnaroundHours { get; set; }

    /// <summary>
    /// The catalogue entry this test is the orderable face of. Service
    /// Management owns both, so a test is created, priced and retired from
    /// there; null only for seeded tests nobody has edited yet.
    /// </summary>
    public int? ProductId { get; set; }
    public Product? Product { get; set; }

    /// <summary>Retired tests stay for past orders but leave the picker.</summary>
    public bool IsActive { get; set; } = true;

    public List<TestParameter> Parameters { get; set; } = new();
}

public class TestParameter
{
    public int Id { get; set; }
    public int LabTestId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// The heading this reading is filed under on the result sheet —
    /// "Macroscopic Examination", "Chemical Examination", and so on.
    ///
    /// A urinalysis is a dozen readings taken three different ways, and run
    /// together they are a wall of words nobody can find anything in. The
    /// clinic groups them on paper, so the sheet has to know the grouping; it
    /// is set here, beside the parameter, because this is where whoever knows
    /// the test is already writing its units and ranges.
    ///
    /// Blank means ungrouped, which is right for a test whose readings are one
    /// list — a blood count does not need a heading inside itself.
    /// </summary>
    public string DisplayCategory { get; set; } = string.Empty;

    public string Unit { get; set; } = string.Empty;
    public string ReferenceRange { get; set; } = string.Empty;

    /// <summary>
    /// The readings offered for this parameter, one per line.
    ///
    /// Colour is YELLOW or LIGHT YELLOW or AMBER; protein is NEGATIVE or TRACE
    /// or a plus count. Typing those by hand all day is slow and spells them a
    /// dozen ways, which makes a column of results impossible to read back. The
    /// options are a list rather than a closed set: entry offers them and still
    /// takes anything typed over them, because a reading nobody anticipated is
    /// a reason to write it down, not a reason to lose it.
    ///
    /// Stored as text rather than rows of its own: it is a short list that is
    /// only ever read and written whole, with the parameter it belongs to.
    /// </summary>
    public string ResultOptions { get; set; } = string.Empty;

    public string? NormalMin { get; set; }
    public string? NormalMax { get; set; }

    /// <summary>The options as a list, blanks and duplicates dropped.</summary>
    public IReadOnlyList<string> OptionList() => SplitOptions(ResultOptions);

    /// <summary>
    /// Splits a stored option list. Newline is the separator; a comma is
    /// honoured too, so a list typed on one line still comes apart.
    /// </summary>
    public static IReadOnlyList<string> SplitOptions(string? stored) =>
        (stored ?? string.Empty)
            .Split(new[] { '\n', '\r', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(o => o.Trim())
            .Where(o => o.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}

/// <summary>
/// A named, reusable set of tests ordered together — Annual Physical Exam,
/// Pre-Employment, and so on. A panel is a starting template, not a fixed
/// bundle: applying it selects its member tests, which can still be added to or
/// removed from before the order is placed.
/// </summary>
public class TestPanel
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<TestPanelItem> Items { get; set; } = new();
}

/// <summary>One test's membership in a panel.</summary>
public class TestPanelItem
{
    public int Id { get; set; }
    public int PanelId { get; set; }
    public TestPanel Panel { get; set; } = null!;
    public int LabTestId { get; set; }
    public LabTest LabTest { get; set; } = null!;
}

public class LabOrder : IChargeLine
{
    public int Id { get; set; }
    public int VisitId { get; set; }
    public Visit Visit { get; set; } = null!;
    public int LabTestId { get; set; }
    public LabTest LabTest { get; set; } = null!;
    public string Status { get; set; } = "Ordered";
    /// <summary>
    /// The test panel this order was placed under (e.g. "Annual Physical Exam"),
    /// snapshotted at order time so the result sheet can group tests by panel.
    /// Empty when the test was ordered on its own rather than as part of a panel.
    /// </summary>
    public string PanelName { get; set; } = string.Empty;

    /// <summary>
    /// What this test was charged at when it was ordered.
    ///
    /// A snapshot, not a lookup. <see cref="LabTest.Price"/> is what the
    /// catalogue asks today, and a visit from last month has to go on adding
    /// up to what was collected for it then. It is also what lets a cancelled
    /// test come off a total exactly, rather than at whatever the price has
    /// since become.
    /// </summary>
    public decimal ChargedAmount { get; set; }

    /// <summary>
    /// What has actually been collected against this one test.
    ///
    /// A visit total only ever answered "has this visit been settled?". It
    /// could not say whether the CBC in front of you had been paid for while
    /// the ultrasound on the same visit had not, so a part-payment either held
    /// back every result or released them all. This is the figure that lets a
    /// test be released on its own, and it is kept in step with
    /// <see cref="Visit.AmountPaid"/> by the allocator - never written by hand.
    /// </summary>
    public decimal AmountPaid { get; set; }

    public string SpecimenBarcode { get; set; } = string.Empty;
    public DateTime? CollectedAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public DateTime? ReleasedAt { get; set; }

    /// <summary>
    /// Set when the order is cancelled. Cancelling puts the supplies the test
    /// drew down back on the shelf, so the stamp is kept: it is the evidence
    /// for the returning movements in the stock ledger.
    /// </summary>
    public DateTime? CancelledAt { get; set; }
    public string CancelledBy { get; set; } = string.Empty;
    public string CancelReason { get; set; } = string.Empty;

    /// <summary>
    /// Free-text findings, used by tests with no measurable parameters —
    /// imaging, ultrasound and heart-station studies are read, not measured.
    /// </summary>
    public string NarrativeFindings { get; set; } = string.Empty;

    /// <summary>Set by the reader when the study is not within normal limits.</summary>
    public bool IsAbnormal { get; set; }

    /// <summary>Display name of whoever last saved results, for the timeline.</summary>
    public string ResultedBy { get; set; } = string.Empty;

    /// <summary>
    /// The four fields below carry a radiology report. A measured test has none
    /// of them: the numbers and their reference ranges say everything. A read
    /// study is an opinion, and the opinion is only worth anything beside the
    /// question it answers and the region it looked at, so the sheet prints
    /// them together.
    /// </summary>
    public string BodyPartExamined { get; set; } = string.Empty;

    /// <summary>Why the study was asked for, in the requesting doctor's words.</summary>
    public string ClinicalData { get; set; } = string.Empty;

    /// <summary>The reader's conclusion. Findings describe; impressions decide.</summary>
    public string Impressions { get; set; } = string.Empty;

    /// <summary>
    /// Anything the reader wants the next clinician to know that is not a
    /// finding or a conclusion - a suggested follow-up, a limitation of the
    /// study. Named ReportRemarks because LabResult.Remarks already annotates
    /// a single parameter, and these two are not the same note.
    /// </summary>
    public string ReportRemarks { get; set; } = string.Empty;

    public List<LabResult> Results { get; set; } = new();

    // A test is a charge like any other as far as the money is concerned.
    // "Cancelled" is carried in two places on an order - the stamp and the
    // status - and either one means the same thing here.
    bool IChargeLine.IsCancelled =>
        CancelledAt is not null ||
        string.Equals(Status, "Cancelled", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The status of a study raised from a booking the patient has not come
    /// in for yet. It puts the study on the diagnostic board - which is the
    /// point, so staff can see what the day holds - while keeping it off the
    /// visit total, because a scan nobody has had is not money owed. It
    /// becomes <c>Ordered</c> when the patient arrives, and that is when the
    /// clinic starts being owed for it.
    /// </summary>
    public const string BookedStatus = "Booked";

    /// <summary>Whether this study is still only a booking.</summary>
    public bool IsBooked =>
        string.Equals(Status, BookedStatus, StringComparison.OrdinalIgnoreCase);

    bool IChargeLine.IsBillable => !((IChargeLine)this).IsCancelled && !IsBooked;

    string IChargeLine.LineDescription => LabTest?.Name ?? string.Empty;
    string IChargeLine.Kind => ChargeKinds.Test;

    // LIS integration fields
    public string? LisStatus { get; set; }         // null | Sent | Acknowledged | Failed
    public string? LisOrderId { get; set; }        // filler order number echoed back by LIS
    public DateTime? LisSentAt { get; set; }
    public DateTime? LisAckedAt { get; set; }
    public string? LisError { get; set; }
}

public class LabResult
{
    public int Id { get; set; }
    public int LabOrderId { get; set; }
    public LabOrder LabOrder { get; set; } = null!;
    public int TestParameterId { get; set; }
    public TestParameter TestParameter { get; set; } = null!;
    public string Value { get; set; } = string.Empty;
    public string Flag { get; set; } = "Normal";
    public string? Remarks { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Bill
{
    public int Id { get; set; }
    public string BillNumber { get; set; } = string.Empty;
    public int VisitId { get; set; }
    public Visit Visit { get; set; } = null!;
    public decimal SubTotal { get; set; }
    public decimal Discount { get; set; }
    public decimal Total { get; set; }
    public decimal AmountPaid { get; set; }
    public decimal Change { get; set; }
    public string PaymentMethod { get; set; } = string.Empty;
    public string Status { get; set; } = "Pending";

    /// <summary>
    /// Who took the money, from the token rather than the request. Without it
    /// a day's takings could be totalled but not attributed, so a shortfall
    /// had no drawer to trace it back to.
    /// </summary>
    public int? TakenByUserId { get; set; }
    public string TakenBy { get; set; } = string.Empty;

    /// <summary>What this payment bought, test by test.</summary>
    public List<BillItem> Items { get; set; } = new();

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One line of a bill: how much of that payment went against one test.
///
/// This is the join between the money and the work. A bill used to record
/// only a lump sum against a visit, so "was this CBC paid for?" had no answer
/// anywhere in the system - only "is this visit settled?". The lines are what
/// a receipt is printed from, and what a day's takings are reconciled against
/// the tests performed to earn them.
/// </summary>
public class BillItem
{
    public int Id { get; set; }
    public int BillId { get; set; }
    public Bill Bill { get; set; } = null!;

    /// <summary>
    /// What this line paid for. Exactly one of the two is set: a receipt line
    /// is either against a test or against a service, never both and never
    /// neither.
    /// </summary>
    public int? LabOrderId { get; set; }
    public LabOrder? LabOrder { get; set; }

    public int? VisitChargeId { get; set; }
    public VisitCharge? VisitCharge { get; set; }

    /// <summary>
    /// The name as it stood when the payment was taken, so an old receipt
    /// still reads the way it was printed after the catalogue moves on.
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>What this test was charged at, copied from the order.</summary>
    public decimal Amount { get; set; }

    /// <summary>How much of this payment was put against it.</summary>
    public decimal AmountPaid { get; set; }
}

public class User
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    /// <summary>Kept in step with the name parts below, so existing screens still read one field.</summary>
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = "Staff";
    public string Email { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;

    public string FirstName { get; set; } = string.Empty;
    public string MiddleName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Suffix { get; set; } = string.Empty;
    public string Sex { get; set; } = string.Empty;
    public DateTime? Birthday { get; set; }
    public string ContactNumber { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;

    /// <summary>
    /// Set to true when an administrator issues a temporary password, so the
    /// account list can show that the holder has not chosen their own yet.
    /// </summary>
    public bool MustChangePassword { get; set; }

    /// <summary>Drives the online/offline dot on the account list.</summary>
    public DateTime? LastLoginAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// A clinic-defined role whose feature set decides what this account sees in
    /// the sidebar. Null means the built-in <see cref="Role"/> drives the nav.
    /// </summary>
    public int? CustomRoleId { get; set; }
    public CustomRole? CustomRole { get; set; }
}

/// <summary>
/// The features a custom role can grant — each maps to one sidebar destination.
/// Kept here so the role editor, the save validation and the sidebar all agree
/// on the same keys.
/// </summary>
public static class CustomRoleFeatures
{
    public static readonly IReadOnlyDictionary<string, string> Labels =
        new Dictionary<string, string>
        {
            ["dashboard"] = "Dashboard",
            ["appointments"] = "Appointments",
            ["reception-queue"] = "Reception Queue",
            // The desk where a patient is registered and their services are
            // ordered, and the counter where what they owe is settled. Two
            // keys, because registering someone and taking their money are
            // separate jobs a clinic may want in separate hands.
            ["cashier"] = "Cashier Desk",
            ["service-payments"] = "Service Payments",
            ["patients"] = "Patients",
            ["laboratory"] = "Laboratory",
            ["doctors"] = "Doctors",
            ["services"] = "Services",
            ["test-panels"] = "Test Panels",
            ["inventory"] = "Inventory",
            ["user-management"] = "User Management",
            ["login-activity"] = "Login Activity",
            ["reports"] = "Reports & Analytics",
        };

    public static readonly string[] All = Labels.Keys.ToArray();

    public static bool IsValid(string key) => Labels.ContainsKey(key);
}

/// <summary>
/// A clinic-exclusive role. Its <see cref="Features"/> — a subset of
/// <see cref="CustomRoleFeatures"/> keys — decide which sidebar destinations an
/// account assigned to it can see.
/// </summary>
public class CustomRole
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    /// <summary>Comma-separated feature keys. Small and read whole, so not a table.</summary>
    public string Features { get; set; } = string.Empty;

    /// <summary>
    /// Comma-separated lab departments (see <see cref="Departments"/>) this role
    /// may work in. Empty means every department — the common case; set it to,
    /// say, "Imaging" for a role that only reads imaging studies.
    /// </summary>
    public string LabCategories { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public List<string> FeatureList() => Features
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToList();

    public List<string> LabCategoryList() => LabCategories
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .ToList();
}

/// <summary>
/// A billable clinic service. Named Product because the cashier sells these
/// through Order/OrderItem; Service Management is the same catalogue seen from
/// the setup side.
/// </summary>
public class Product
{
    public int Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>See <see cref="ServiceCategories"/>.</summary>
    public string Category { get; set; } = string.Empty;
    public decimal Price { get; set; }
    /// <summary>Amount rebated to the referring party for this service.</summary>
    public decimal RebateAmount { get; set; }
    /// <summary>
    /// Default minutes this service takes in an appointment block. A block can
    /// override it for its own day (<see cref="AppointmentBatch.ServiceDurationsJson"/>);
    /// this is the clinic-wide default set on the Services screen.
    /// </summary>
    public int DurationMinutes { get; set; } = 15;
    public bool IsActive { get; set; } = true;

    public string Description { get; set; } = string.Empty;

    /// <summary>Eligible for the statutory 20% senior citizen / PWD discount.</summary>
    public bool SeniorPwdDiscount { get; set; }
    /// <summary>Claimable against PhilHealth.</summary>
    public bool PhilHealthCovered { get; set; }

    /// <summary>Reagents and consumables drawn down when the service is performed.</summary>
    public List<ServiceInventoryItem> RequiredItems { get; set; } = new();

    /// <summary>
    /// Set for services that can be ordered rather than only billed. The
    /// measured parameters live on the test, which is what the LIS maps its
    /// observations onto.
    /// </summary>
    public LabTest? LabTest { get; set; }
}

/// <summary>The service categories offered on the Add Service form, in order.</summary>
public static class ServiceCategories
{
    // "Ultrasound" is no longer offered as its own category — imaging and
    // ultrasound services share the Imaging line now.
    public static readonly string[] All =
    {
        "Consultation", "Laboratory", "Imaging", "Heart Station",
        "Procedure", "Vaccination", "Dental", "Physical Therapy", "Others"
    };

    /// <summary>
    /// Categories that are ordered rather than only billed, and the console
    /// each lands on. A service outside this set has no orderable test. The
    /// "Ultrasound" key is kept so services created under it before the merge
    /// still resolve — now onto the Imaging line.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> DepartmentByCategory =
        new Dictionary<string, string>
        {
            ["Laboratory"] = Departments.Laboratory,
            ["Imaging"] = Departments.Imaging,
            ["Ultrasound"] = Departments.Imaging,
            ["Heart Station"] = Departments.HeartStation
        };

    public static string? CategoryForDepartment(string? department) =>
        DepartmentByCategory.FirstOrDefault(p => p.Value == department).Key;
}

public class Order
{
    public int Id { get; set; }
    public string OrderCode { get; set; } = string.Empty;
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public string Status { get; set; } = "Draft"; // Draft | Ordered | Cancelled | Completed
    public string Referrer { get; set; } = string.Empty;
    public string Tags { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    public string ContactNumber { get; set; } = string.Empty;
    public string ContactEmail { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public decimal SubTotal { get; set; }
    public decimal Total { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<OrderItem> Items { get; set; } = new();
}

public class OrderItem
{
    public int Id { get; set; }
    public int OrderId { get; set; }
    public Order Order { get; set; } = null!;
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int Quantity { get; set; } = 1;
    public decimal UnitPrice { get; set; }
    public decimal LineTotal { get; set; }
}

/// <summary>
/// A walk-in ticket. QueueNumber restarts at 1 each QueueDate, so the pair
/// (QueueDate, QueueNumber) is what the printed slip and the display board show.
/// </summary>
public class QueueEntry
{
    public int Id { get; set; }
    public int QueueNumber { get; set; }
    public DateTime QueueDate { get; set; }
    public string PatientName { get; set; } = string.Empty;
    /// <summary>Set when the walk-in matches an existing registered patient.</summary>
    public int? PatientId { get; set; }
    public Patient? Patient { get; set; }
    public string Status { get; set; } = "Waiting"; // Waiting | Called | Served | Skipped
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
    public DateTime? CalledAt { get; set; }
}

public class Doctor
{
    public int Id { get; set; }
    public string DoctorCode { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string MiddleName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public string Suffix { get; set; } = string.Empty;
    public string Gender { get; set; } = string.Empty;
    public string Specialty { get; set; } = string.Empty;
    public string SubSpecialty { get; set; } = string.Empty;
    /// <summary>"In-House" or "Outside" — drives list ordering and referral tallies.</summary>
    public string Affiliation { get; set; } = "In-House";
    public string Email { get; set; } = string.Empty;
    public string ContactNumber { get; set; } = string.Empty;

    // Licensing
    public string PrcLicenseNumber { get; set; } = string.Empty;
    public DateTime? PrcLicenseExpiry { get; set; }
    public string PtrNumber { get; set; } = string.Empty;
    public string S2LicenseNumber { get; set; } = string.Empty;
    public string TinNumber { get; set; } = string.Empty;

    // Practice
    public decimal ConsultationFee { get; set; }
    public decimal FollowUpFee { get; set; }
    public decimal SpecialistFee { get; set; }
    public string Bio { get; set; } = string.Empty;

    public bool IsActive { get; set; } = true;

    // Signature — goes on released results and certificates.
    //
    // Held in the row rather than on disk, like the patient result files: one
    // database is one backup, and a signature that outlived its file would
    // leave documents unsignable with no sign of why.
    public byte[]? SignatureImage { get; set; }
    public string SignatureContentType { get; set; } = string.Empty;
    public string SignatureFileName { get; set; } = string.Empty;
    public DateTime? SignatureUploadedAt { get; set; }

    /// <summary>Optional link to a login account, granting the doctor system access.</summary>
    public int? UserId { get; set; }
    public User? User { get; set; }
    public List<DoctorSchedule> Schedules { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One row per weekday defining a doctor's available hours.</summary>
public class DoctorSchedule
{
    public int Id { get; set; }
    public int DoctorId { get; set; }
    public Doctor Doctor { get; set; } = null!;
    /// <summary>0 = Sunday through 6 = Saturday, matching <see cref="System.DayOfWeek"/>.</summary>
    public int DayOfWeek { get; set; }
    public bool IsAvailable { get; set; } = true;
    /// <summary>Wall-clock times stored as "HH:mm" — no timezone conversion wanted.</summary>
    public string StartTime { get; set; } = "08:00";
    public string EndTime { get; set; } = "17:00";
}

/// <summary>
/// One date a doctor is not available, set ahead of time: leave, a
/// conference, a hospital duty. It overrides the weekly schedule for that
/// date alone, so the desk can block out a Tuesday without unpicking every
/// Tuesday.
/// </summary>
public class DoctorDayOff
{
    public int Id { get; set; }
    public int DoctorId { get; set; }
    public Doctor Doctor { get; set; } = null!;
    /// <summary>The date blocked out. The time of day lives in the fields below.</summary>
    public DateTime Date { get; set; }
    public string Reason { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// True for the whole date, which is what a day off has always meant, and
    /// the default - so every row written before part-days existed still reads
    /// as a full day.
    /// </summary>
    public bool IsAllDay { get; set; } = true;

    /// <summary>
    /// Wall-clock "HH:mm", as with <see cref="DoctorSchedule"/> - no timezone
    /// conversion wanted. Blank when <see cref="IsAllDay"/>.
    /// </summary>
    public string StartTime { get; set; } = string.Empty;
    public string EndTime { get; set; } = string.Empty;

    /// <summary>Whether a wall-clock "HH:mm" falls inside this block.</summary>
    public bool Covers(string time)
    {
        if (IsAllDay) return true;
        if (StartTime.Length == 0 || EndTime.Length == 0) return true;

        // Half-open: a block ending at 10:00 leaves 10:00 itself bookable, so
        // two blocks can meet without swallowing the slot where they touch.
        return string.CompareOrdinal(time, StartTime) >= 0
            && string.CompareOrdinal(time, EndTime) < 0;
    }

    /// <summary>Whether this block overlaps another window on the same date.</summary>
    public bool Overlaps(bool otherAllDay, string otherStart, string otherEnd)
    {
        if (IsAllDay || otherAllDay) return true;
        if (StartTime.Length == 0 || EndTime.Length == 0) return true;
        if (otherStart.Length == 0 || otherEnd.Length == 0) return true;

        return string.CompareOrdinal(StartTime, otherEnd) < 0
            && string.CompareOrdinal(otherStart, EndTime) < 0;
    }

    /// <summary>"all day" or "9:00 AM - 11:30 AM", for messages and lists.</summary>
    public string Window() =>
        IsAllDay || StartTime.Length == 0 || EndTime.Length == 0
            ? "all day"
            : $"{ClockTime.Display(StartTime)} - {ClockTime.Display(EndTime)}";
}

/// <summary>
/// Wall-clock "HH:mm" values - the form every schedule in this app stores its
/// times in. Parsing and display live here so the doctor's week, the session
/// blocks and the out-of-office windows all read a time the same way, in clinic
/// local time with no conversion.
/// </summary>
public static class ClockTime
{
    /// <summary>"9:5" becomes "09:05"; anything unparseable comes back blank.</summary>
    public static string Normalise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        return TimeSpan.TryParse(value.Trim(),
                   System.Globalization.CultureInfo.InvariantCulture, out var parsed)
               && parsed >= TimeSpan.Zero
               && parsed < TimeSpan.FromDays(1)
            ? $"{parsed.Hours:D2}:{parsed.Minutes:D2}"
            : string.Empty;
    }

    /// <summary>True for a value <see cref="Normalise"/> can make sense of.</summary>
    public static bool IsValid(string? value) => Normalise(value).Length > 0;

    /// <summary>"13:00" as "1:00 PM".</summary>
    public static string Display(string? value) =>
        TimeSpan.TryParse(value, out var parsed)
            ? DateTime.Today.Add(parsed).ToString("h:mm tt")
            : value ?? string.Empty;
}

/// <summary>
/// A date the clinic itself is closed — a public holiday, a company event.
/// It blocks every doctor at once, so a holiday is entered once rather than
/// against each of them in turn.
/// </summary>
public class ClinicHoliday
{
    public int Id { get; set; }
    /// <summary>Date only; the time of day is never used.</summary>
    public DateTime Date { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A certificate issued to a patient or to an unregistered walk-in. Exactly one
/// of PatientId / WalkInName identifies the recipient — see IssuedTo.
/// </summary>
public class MedicalCertificate
{
    public int Id { get; set; }
    public string CertificateNumber { get; set; } = string.Empty;

    /// <summary>Set when issued to a registered patient.</summary>
    public int? PatientId { get; set; }
    public Patient? Patient { get; set; }

    /// <summary>Set instead of PatientId for an express walk-in.</summary>
    public string WalkInName { get; set; } = string.Empty;
    public string WalkInAge { get; set; } = string.Empty;
    public string WalkInAddress { get; set; } = string.Empty;

    public int DoctorId { get; set; }
    public Doctor Doctor { get; set; } = null!;

    public DateTime IssueDate { get; set; } = DateTime.Today;
    /// <summary>General | Work | School</summary>
    public string Template { get; set; } = "General";

    public string Diagnosis { get; set; } = string.Empty;
    public string Recommendation { get; set; } = string.Empty;
    /// <summary>Internal or footer notes, not usually printed in the body.</summary>
    public string Remarks { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Appointment
{
    public int Id { get; set; }
    public string AppointmentCode { get; set; } = string.Empty;
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public int DoctorId { get; set; }
    public Doctor Doctor { get; set; } = null!;
    public string Service { get; set; } = "General Consultation";
    public DateTime ScheduledAt { get; set; }
    public string Type { get; set; } = "Scheduled";   // Scheduled | Walk-in | Follow-up
    /// <summary>Scheduled | Confirmed | CheckedIn | InProgress | Completed | Cancelled | NoShow | Pending</summary>
    public string Status { get; set; } = "Scheduled";
    public string ChiefComplaint { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    /// <summary>
    /// What the desk needs to remember about this patient right now —
    /// "stepped out for lunch, back 12:30", "waiting in the car", "gone for
    /// an X-ray first". It belongs to the day rather than to the record: it
    /// is read off the board while the queue is running and means nothing
    /// afterwards, which is why it is not the clinical Notes above.
    /// </summary>
    public string WaitingNote { get; set; } = string.Empty;

    public bool IsArchived { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// The session block this appointment sits in. Null for appointments booked
    /// before batching existed, and for any booked at an exact time outside the
    /// blocks — both still work, they simply do not appear in the batch board.
    /// </summary>
    public int? BatchId { get; set; }
    public AppointmentBatch? Batch { get; set; }

    /// <summary>
    /// Order of service within the batch, 1-based and contiguous. Assigned on
    /// booking as the next free number, so the default is first come, first
    /// served; the front desk overrides it by dragging when someone is late.
    /// </summary>
    public int QueuePosition { get; set; }

    /// <summary>
    /// Minutes this one patient is given, overriding what the service normally
    /// takes. Null means they take the service's usual time. Set when a case is
    /// known to run long or short, and it must not move the service default.
    /// </summary>
    public int? DurationMinutes { get; set; }
}

/// <summary>
/// A record that results left the clinic — emailed to the patient or printed
/// for them. Results are patient information, so who released what, to whom
/// and when has to be answerable afterwards; a failed send is kept too.
/// </summary>
public class ResultDelivery
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public int DoctorId { get; set; }
    public Doctor Doctor { get; set; } = null!;

    /// <summary>Email | Print</summary>
    public string Channel { get; set; } = "Email";
    /// <summary>Where it went. Blank for a printout.</summary>
    public string SentTo { get; set; } = string.Empty;

    /// <summary>Comma-separated ids of what was included, for the audit trail.</summary>
    public string LabOrderIds { get; set; } = string.Empty;
    public string DocumentIds { get; set; } = string.Empty;

    public bool IncludeSignature { get; set; }

    /// <summary>Sent | Printed | Failed</summary>
    public string Status { get; set; } = "Sent";
    public string FailureReason { get; set; } = string.Empty;

    /// <summary>Username of the staff member who did it.</summary>
    public string SentBy { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One sign-in attempt — successful or not, password or single sign-on, staff
/// or patient. Kept so an administrator can see who got in, who tried and
/// failed, and from where. A failed attempt records the name that was typed,
/// since no account is known at that point.
/// </summary>
public class LoginActivity
{
    public int Id { get; set; }

    /// <summary>The username / email / patient code as typed at sign-in.</summary>
    public string UsernameAttempted { get; set; } = string.Empty;

    /// <summary>The matched account, once known. Null for a failed attempt.</summary>
    public int? UserId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;

    /// <summary>Password | SSO</summary>
    public string Method { get; set; } = "Password";
    /// <summary>Staff | Patient</summary>
    public string Audience { get; set; } = "Staff";

    public bool Success { get; set; }
    public string FailureReason { get; set; } = string.Empty;

    public string IpAddress { get; set; } = string.Empty;
    public string UserAgent { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A live "forgot my password" link.
///
/// The link itself is never stored. What is kept is a SHA-256 of it, so a
/// reader of this table - a backup, a support query, a leaked dump - holds
/// nothing they can sign in with. Redeeming hashes the token from the URL the
/// same way and looks for the match.
///
/// Short-lived and single-use. Issuing a new one retires whatever was
/// outstanding, so the most recent mail is always the one that works and an
/// older link found in an inbox months later opens nothing.
/// </summary>
public class PasswordResetToken
{
    public int Id { get; set; }

    public int UserId { get; set; }
    public User User { get; set; } = null!;

    /// <summary>SHA-256 of the token, hex. Never the token.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTime ExpiresAt { get; set; }

    /// <summary>Set the moment it is spent, so it cannot be spent twice.</summary>
    public DateTime? UsedAt { get; set; }

    /// <summary>
    /// Set when a later request, or the reset itself, retires this one. A
    /// retired token is kept rather than deleted: the row is the evidence
    /// that a reset was asked for at all.
    /// </summary>
    public DateTime? RetiredAt { get; set; }

    /// <summary>Where the request came from, for an administrator reviewing it.</summary>
    public string RequestedFromIp { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

// ============================================================
// Appointment batches — the clinic works in session blocks
// ============================================================

/// <summary>
/// The standing definition of a block for one weekday: "Monday, 9:00–12:00,
/// five patients". Days inherit these, so nobody has to lay out the blocks
/// every morning.
/// </summary>
public class AppointmentBatchTemplate
{
    public int Id { get; set; }
    /// <summary>0 = Sunday through 6 = Saturday, matching <see cref="System.DayOfWeek"/>.</summary>
    public int DayOfWeek { get; set; }
    /// <summary>Wall-clock "HH:mm", as with <see cref="DoctorSchedule"/> — no timezone conversion wanted.</summary>
    public string StartTime { get; set; } = "09:00";
    public string EndTime { get; set; } = "12:00";
    /// <summary>Legacy seat count — no longer enforced; blocks are capped by their minute budget.</summary>
    public int Capacity { get; set; } = 5;
    /// <summary>
    /// Minutes each service consumes, as a JSON object (service name → minutes),
    /// e.g. {"General Consultation":10}. Services not listed fall back to
    /// <see cref="DefaultServiceMinutes"/>. Per block, so a procedure session can
    /// allot more time to the same service than a consultation one.
    /// </summary>
    public string ServiceDurationsJson { get; set; } = "{}";
    /// <summary>Minutes assumed for a service with no explicit mapping.</summary>
    public int DefaultServiceMinutes { get; set; } = 15;
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// A block on a specific date. Copied from the template the first time that
/// date is opened rather than referencing it, so editing today's capacity
/// does not rewrite history or change next week.
/// </summary>
public class AppointmentBatch
{
    public int Id { get; set; }
    /// <summary>Date only; the time of day lives in StartTime/EndTime.</summary>
    public DateTime BatchDate { get; set; }
    public string StartTime { get; set; } = "09:00";
    public string EndTime { get; set; } = "12:00";
    /// <summary>Legacy seat count — no longer enforced; blocks are capped by their minute budget.</summary>
    public int Capacity { get; set; } = 5;
    /// <summary>
    /// Minutes each service consumes in this block, as a JSON object
    /// (service name → minutes). Services not listed fall back to
    /// <see cref="DefaultServiceMinutes"/>. See <see cref="AppointmentBatchTemplate"/>.
    /// </summary>
    public string ServiceDurationsJson { get; set; } = "{}";
    /// <summary>Minutes assumed for a service with no explicit mapping.</summary>
    public int DefaultServiceMinutes { get; set; } = 15;
    /// <summary>Closed blocks keep their patients but accept no new bookings.</summary>
    public bool IsClosed { get; set; }
    /// <summary>Which template it came from, or null when added by hand for one day.</summary>
    public int? TemplateId { get; set; }
    public ICollection<Appointment> Appointments { get; set; } = new List<Appointment>();
}

// ============================================================
// Patient chart — the clinical record that hangs off a patient
// ============================================================

/// <summary>
/// A substance the patient reacts to. Kept as rows rather than one free-text
/// field so the chart banner can list them and a reaction can carry a severity.
/// </summary>
public class PatientAllergy
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public string Substance { get; set; } = string.Empty;
    /// <summary>Mild | Moderate | Severe. Blank when not assessed.</summary>
    public string Severity { get; set; } = string.Empty;
    public string Reaction { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class PatientMedication
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public string Name { get; set; } = string.Empty;
    public string Dosage { get; set; } = string.Empty;
    public string Frequency { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A SOAP (Subjective, Objective, Assessment, Plan) consultation note.
///
/// "Simple" captures the four narrative sections; "Advanced" adds an objective
/// remarks field and a list of coded diagnoses. The coded diagnoses are stored
/// as a JSON array rather than their own table, so a note is one row and the
/// Advanced extras do not complicate the schema.
/// </summary>
public class SoapNote
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;

    /// <summary>Simple | Advanced — which editor the note was written in.</summary>
    public string Mode { get; set; } = "Simple";

    /// <summary>Clinic label shown on the note; free text, blank reads as "No Clinic".</summary>
    public string Clinic { get; set; } = string.Empty;

    /// <summary>The consultation date the note is filed under.</summary>
    public DateTime NoteDate { get; set; } = DateTime.UtcNow;

    // Subjective
    public string ChiefComplaint { get; set; } = string.Empty;
    public string HistoryOfPresentIllness { get; set; } = string.Empty;

    // Objective (Advanced)
    public string ObjectiveRemarks { get; set; } = string.Empty;

    // Assessment — the free-text diagnosis box, plus optional coded rows.
    public string Assessment { get; set; } = string.Empty;
    /// <summary>JSON array of { description, icd10 } — the Advanced coded diagnoses.</summary>
    public string DiagnosesJson { get; set; } = string.Empty;

    // Plan
    public string Plan { get; set; } = string.Empty;

    /// <summary>Display name of the clinician who wrote it, as at the time.</summary>
    public string CreatedBy { get; set; } = string.Empty;

    /// <summary>
    /// The account that wrote the note. This, not <see cref="CreatedBy"/>, is
    /// what "may this doctor edit it?" is answered from: a display name is not
    /// an identity, and two clinicians can share one. Null for notes written
    /// before the column existed, which fall back to matching on the name.
    /// </summary>
    public int? CreatedByUserId { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When the note was last actually saved as an edit - null until it is.
    ///
    /// Kept apart from <see cref="UpdatedAt"/>, which is stamped on creation
    /// too and so cannot tell a note nobody has touched from one edited the
    /// moment it was written. The chart's "Edited" marker reads this.
    /// </summary>
    public DateTime? LastEditedAt { get; set; }

    /// <summary>Display name of whoever last saved an edit. Blank until edited.</summary>
    public string LastEditedBy { get; set; } = string.Empty;

    /// <summary>Account that last saved an edit. Null until edited.</summary>
    public int? LastEditedByUserId { get; set; }

    /// <summary>Scans, photographs and PDFs filed with this note.</summary>
    public List<SoapAttachment> Attachments { get; set; } = new();
}

/// <summary>
/// A file filed with one SOAP note.
///
/// Mostly this is a chart from somewhere else: a patient who has been seen
/// at another clinic arrives with their records, and those are scanned or
/// photographed here so the consultation can be written against what has
/// already been done. Whatever else gets attached — a photograph of a
/// finding, a report handed over on paper — files the same way.
///
/// Kept apart from <see cref="PatientDocument"/> on purpose: a patient
/// document is a result this clinic produced, filed under a department and
/// a study date, where this is outside material read alongside one
/// consultation and goes when that note goes. Stored as bytes in the row,
/// the same as a patient document, so a clinic running on nothing but the
/// database still has its files.
/// </summary>
public class SoapAttachment
{
    public int Id { get; set; }
    public int SoapNoteId { get; set; }
    public SoapNote SoapNote { get; set; } = null!;

    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string UploadedBy { get; set; } = string.Empty;
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public byte[] Content { get; set; } = Array.Empty<byte>();
}

/// <summary>One past or ongoing condition in the patient's medical history.</summary>
public class PatientCondition
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public string Condition { get; set; } = string.Empty;
    /// <summary>Free text ("2019", "childhood") — patients rarely recall a date.</summary>
    public string DiagnosedOn { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One set of vitals taken at a point in time. Every field is nullable: a
/// nurse may record a temperature alone, and a stored 0 would read as a
/// measurement of zero rather than "not taken".
/// </summary>
public class VitalSignRecord
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;
    public DateTime RecordedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Display name of the clinician who took them.</summary>
    public string RecordedBy { get; set; } = string.Empty;

    public int? SystolicBp { get; set; }
    public int? DiastolicBp { get; set; }
    public int? HeartRate { get; set; }
    public int? RespiratoryRate { get; set; }
    public decimal? TemperatureC { get; set; }
    public decimal? WeightKg { get; set; }
    public decimal? HeightCm { get; set; }
    public int? OxygenSaturation { get; set; }
    public string Notes { get; set; } = string.Empty;
}

/// <summary>
/// A result file attached to the patient chart — typically a PDF from an
/// outside provider. Bytes live in the row: SQLite handles blobs of this size
/// fine, and a single file keeps backup and deletion honest (no orphans on
/// disk once the patient is removed).
/// </summary>
public class PatientDocument
{
    public int Id { get; set; }
    public int PatientId { get; set; }
    public Patient Patient { get; set; } = null!;

    /// <summary>Which service line the result came from — see <see cref="Departments"/>.</summary>
    public string Department { get; set; } = Departments.Laboratory;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    /// <summary>Date the study was performed, which is not the upload date.</summary>
    public DateTime ResultDate { get; set; } = DateTime.Today;
    public string UploadedBy { get; set; } = string.Empty;
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public byte[] Content { get; set; } = Array.Empty<byte>();
}

// ============================================================
// Inventory — stock the clinic consumes or owns
// ============================================================

/// <summary>What an inventory item fundamentally is, which decides how it is counted.</summary>
public static class ItemTypes
{
    public const string Medicine = "Medicine";
    public const string Consumable = "Consumable";
    public const string Asset = "Asset";

    public static readonly string[] All = { Medicine, Consumable, Asset };
}

/// <summary>A grouping the clinic defines itself, e.g. "ultrasound supplies".</summary>
public class InventoryCategory
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Supplier
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string ContactPerson { get; set; } = string.Empty;
    public string ContactNumber { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class InventoryItem
{
    public int Id { get; set; }

    /// <summary>Medicine | Consumable | Asset — see <see cref="ItemTypes"/>.</summary>
    public string ItemType { get; set; } = ItemTypes.Medicine;

    /// <summary>Optional: an item may sit uncategorised.</summary>
    public int? CategoryId { get; set; }
    public InventoryCategory? Category { get; set; }

    /// <summary>Generic name for a medicine, plain item name otherwise.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>Brand for a medicine, manufacturer otherwise.</summary>
    public string BrandName { get; set; } = string.Empty;
    public string Dosage { get; set; } = string.Empty;

    public int? SupplierId { get; set; }
    public Supplier? Supplier { get; set; }

    /// <summary>How stock is held and counted, e.g. Box.</summary>
    public string UnitOfMeasure { get; set; } = "Piece";
    /// <summary>
    /// Optional smaller unit the stock breaks down into, e.g. Box of Tablets.
    /// Blank when the item is only ever handled whole.
    /// </summary>
    public string SubUnit { get; set; } = string.Empty;
    /// <summary>Sub-units per unit. Only meaningful when SubUnit is set.</summary>
    public int? ConversionFactor { get; set; }

    public string Sku { get; set; } = string.Empty;
    public decimal CostPrice { get; set; }
    public decimal SellingPrice { get; set; }

    /// <summary>Stock on hand, counted in UnitOfMeasure.</summary>
    public int CurrentStock { get; set; }
    /// <summary>At or below this, the item is flagged for reordering.</summary>
    public int ReorderLevel { get; set; } = 10;
    public int MinOrderQty { get; set; } = 1;

    public string Description { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A reagent or consumable a service draws down when performed. The quantity
/// is expressed in the item's own unit of measure.
/// </summary>
public class ServiceInventoryItem
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public int InventoryItemId { get; set; }
    public InventoryItem InventoryItem { get; set; } = null!;
    public int Quantity { get; set; } = 1;
}

/// <summary>Why a stock level changed — see <see cref="StockMovement"/>.</summary>
public static class StockMovementTypes
{
    /// <summary>Stock received into the store.</summary>
    public const string StockIn = "Stock In";
    /// <summary>Stock issued or consumed, recorded by hand.</summary>
    public const string StockOut = "Stock Out";
    /// <summary>A manual correction either way (recount, breakage, write-off).</summary>
    public const string Adjustment = "Adjustment";
    /// <summary>Drawn down automatically when a test that uses it is ordered.</summary>
    public const string AutoDeduction = "Auto-Deduction";
    /// <summary>Put back automatically when that test is cancelled.</summary>
    public const string AutoReturn = "Auto-Return";

    public static readonly string[] All =
        { StockIn, StockOut, Adjustment, AutoDeduction, AutoReturn };
}

/// <summary>
/// One change to an item's stock on hand — the audit trail behind every
/// stock-in, stock-out, manual correction and automatic deduction. Kept so the
/// running balance can always be explained after the fact.
/// </summary>
public class StockMovement
{
    public int Id { get; set; }
    public int InventoryItemId { get; set; }
    public InventoryItem InventoryItem { get; set; } = null!;

    /// <summary>See <see cref="StockMovementTypes"/>.</summary>
    public string MovementType { get; set; } = StockMovementTypes.Adjustment;

    /// <summary>Signed change applied to stock on hand (negative for an outflow).</summary>
    public int QuantityChange { get; set; }
    /// <summary>Stock on hand immediately after this movement.</summary>
    public int BalanceAfter { get; set; }

    public string Reason { get; set; } = string.Empty;
    /// <summary>What caused it — a visit code, a batch number, a document ref.</summary>
    public string Reference { get; set; } = string.Empty;
    /// <summary>Username of whoever did it, or "system" for an automatic draw.</summary>
    public string PerformedBy { get; set; } = string.Empty;

    /// <summary>The batch a stock-in created, where one was given.</summary>
    public int? BatchId { get; set; }
    public StockBatch? Batch { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A received lot of an item, carrying its own expiry. Stock-in creates one;
/// outflows draw the soonest-to-expire lot first, which is what drives the
/// expiration warnings. Legacy stock with no batch is still counted in
/// <see cref="InventoryItem.CurrentStock"/>.
/// </summary>
public class StockBatch
{
    public int Id { get; set; }
    public int InventoryItemId { get; set; }
    public InventoryItem InventoryItem { get; set; } = null!;

    public string BatchNumber { get; set; } = string.Empty;
    public DateTime? ExpiryDate { get; set; }

    public int QuantityReceived { get; set; }
    public int QuantityRemaining { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// The nearest expiry-reminder milestone already emailed for this lot, in
    /// months (3, 2, 1), or 0 if none. Stops the same milestone being emailed
    /// twice as the daily check re-runs.
    /// </summary>
    public int ExpiryNoticeStage { get; set; }
}

/// <summary>
/// A reagent or consumable a lab test draws down when it is ordered. The clinic
/// analogue of <see cref="ServiceInventoryItem"/>, but keyed on the test that is
/// actually ordered on a visit rather than the cashier's product.
/// </summary>
public class TestInventoryItem
{
    public int Id { get; set; }
    public int LabTestId { get; set; }
    public LabTest LabTest { get; set; } = null!;
    public int InventoryItemId { get; set; }
    public InventoryItem InventoryItem { get; set; } = null!;
    public int Quantity { get; set; } = 1;
}

// ============================================================
// Images filed against a diagnostic order
// ============================================================

/// <summary>
/// A still filed against one diagnostic order: an ultrasound capture, a
/// tracing photographed off the machine, a slide from a semen analysis.
///
/// Stored as bytes in the row, exactly as <see cref="PatientDocument"/> and
/// <see cref="SoapAttachment"/> are, rather than on disk or in a bucket: one
/// database is one backup, and the clinic already has nowhere else for files
/// to live. There is deliberately no public URL - the bytes come back only
/// through the authenticated endpoint, which checks the image belongs to the
/// order and the order to the patient being asked about.
/// </summary>
public class LabOrderImage
{
    public int Id { get; set; }

    /// <summary>The order the image was taken for. Cascades, so an image never outlives it.</summary>
    public int LabOrderId { get; set; }
    public LabOrder LabOrder { get; set; } = null!;

    /// <summary>
    /// The patient the order was for, copied here at upload time. Denormalised
    /// on purpose: it is what the access check reads, so a mis-set order id
    /// cannot quietly file one patient's image under another's chart.
    /// </summary>
    public int PatientId { get; set; }

    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "image/jpeg";
    public long SizeBytes { get; set; }
    public string Caption { get; set; } = string.Empty;

    public string UploadedBy { get; set; } = string.Empty;
    public int? UploadedByUserId { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;

    public byte[] Content { get; set; } = Array.Empty<byte>();
}

/// <summary>
/// The procedures the Procedures calendar books, and the catalogue entry each
/// one stands for.
///
/// These names were only ever a booking vocabulary: the board offered
/// "Ultrasound", "IUI" and "Semen Analysis", but nothing tied them to a
/// service anyone could order, charge for or report on. IUI had no catalogue
/// entry at all, which also left the <see cref="LabImaging.LaboratoryStudies"/>
/// entry for it pointing at a test that did not exist. Booking one is now a
/// real order on the Diagnostics board, so the study can be read, have its
/// images filed, and be printed for the patient.
///
/// The prices here are only used to create an entry that is missing. Once a
/// service exists, Service Management owns it and nothing here touches it
/// again - so a clinic that re-prices an ultrasound keeps its price.
/// </summary>
public static class ProcedureServices
{
    /// <param name="Name">Matched against the appointment's service, and against the catalogue, by name.</param>
    /// <param name="Category">A <see cref="ServiceCategories"/> value, which decides the Diagnostics tab.</param>
    /// <param name="Code">The service code, which doubles as the test code the analyser quotes back.</param>
    /// <param name="DefaultPrice">Only applied when the service is created; never an update.</param>
    public sealed record Definition(string Name, string Category, string Code, decimal DefaultPrice);

    public static readonly IReadOnlyList<Definition> All = new[]
    {
        // A generic ultrasound, which is what the board books. The specific
        // study - transvaginal, pelvic, breast, follicle monitoring - is its
        // own service, and the visit's test can be swapped for one of those
        // once the sonologist knows which was done.
        new Definition("Ultrasound", "Imaging", "US-000", 1200m),

        // Priced at zero deliberately: nothing in the catalogue hints at what
        // this clinic charges for an IUI, and a wrong price on an invoice is
        // worse than an obvious blank. Set it in Service Management.
        new Definition("IUI", "Laboratory", "IUI-001", 0m),

        // Already in the catalogue at 900; listed so the set is the whole
        // vocabulary rather than only the part that was missing.
        new Definition("Semen Analysis", "Laboratory", "LAB-003", 900m),
    };

    /// <summary>
    /// Services booked from the Procedures calendar; every other service counts
    /// as a consultation. Mirrors PROCEDURE_SERVICES on the UI.
    /// </summary>
    public static readonly HashSet<string> Names =
        new(All.Select(d => d.Name), StringComparer.OrdinalIgnoreCase);

    public static bool IsProcedure(string? service) =>
        !string.IsNullOrWhiteSpace(service) && Names.Contains(service);
}

/// <summary>
/// Which diagnostic work can carry images, and what an image may be.
///
/// Imaging and Heart Station are read off pictures, so every study on those
/// lines takes them. In the laboratory only the two studies that produce an
/// image do - an IUI and a semen analysis - which is why this is a named set
/// rather than a flag on every test, in the same shape as
/// <c>AppointmentBatchesController.ProcedureServices</c>.
/// </summary>
public static class LabImaging
{
    /// <summary>Laboratory studies that produce an image worth filing.</summary>
    public static readonly HashSet<string> LaboratoryStudies =
        new(StringComparer.OrdinalIgnoreCase) { "IUI", "Semen Analysis" };

    /// <summary>Departments where every study takes images.</summary>
    private static readonly HashSet<string> ImageDepartments =
        new(StringComparer.OrdinalIgnoreCase)
        {
            Departments.Imaging, Departments.Ultrasound, Departments.HeartStation
        };

    /// <summary>What an uploaded image may be. JPG/JPEG and PNG only.</summary>
    public static readonly HashSet<string> ContentTypes =
        new(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/jpg", "image/png" };

    /// <summary>Per image. A photograph off a machine, not a study archive.</summary>
    public const long MaxBytes = 10 * 1024 * 1024;

    /// <summary>Whether this study may carry images at all.</summary>
    public static bool Allows(string? department, string? testName, string? testCode)
    {
        if (department is not null && ImageDepartments.Contains(department)) return true;

        return (testName is not null && LaboratoryStudies.Contains(testName.Trim()))
            || (testCode is not null && LaboratoryStudies.Contains(testCode.Trim()));
    }

    /// <summary>Whether the file's declared type and name agree with an accepted image.</summary>
    public static bool IsAcceptedImage(string? contentType, string? fileName)
    {
        if (contentType is not null && ContentTypes.Contains(contentType)) return true;

        // Some scanners and phones send application/octet-stream; fall back to
        // the extension rather than refusing a perfectly ordinary JPEG.
        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        return ext is ".jpg" or ".jpeg" or ".png";
    }

    /// <summary>The stored content type for a file, normalised from its name when needed.</summary>
    public static string NormaliseContentType(string? contentType, string? fileName)
    {
        if (contentType is not null && ContentTypes.Contains(contentType))
            return contentType.Equals("image/jpg", StringComparison.OrdinalIgnoreCase)
                ? "image/jpeg"
                : contentType.ToLowerInvariant();

        return Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => string.Empty
        };
    }
}

// ============================================================
// Audit trail
// ============================================================

/// <summary>
/// One recorded change to a clinical record that somebody may later have to
/// answer for: a consultation note edited or deleted, a patient's personal
/// details rewritten.
///
/// Append-only. Nothing in the app updates or removes a row, and the entry
/// outlives the record it describes - a deleted note's row is the only
/// remaining evidence that the note existed at all, so it carries a readable
/// summary rather than a foreign key that would cascade away with it.
/// </summary>
public class AuditLog
{
    public int Id { get; set; }

    /// <summary>What was acted on: "SoapNote", "Patient". See <see cref="AuditEntities"/>.</summary>
    public string EntityType { get; set; } = string.Empty;

    /// <summary>The record's id, kept as a plain number with no FK, on purpose.</summary>
    public int EntityId { get; set; }

    /// <summary>The patient whose chart it belongs to, when there is one.</summary>
    public int? PatientId { get; set; }

    /// <summary>Created | Updated | Deleted - see <see cref="AuditActions"/>.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>The account that did it, from the token and nowhere else.</summary>
    public int? PerformedByUserId { get; set; }
    public string PerformedBy { get; set; } = string.Empty;
    public string PerformedByRole { get; set; } = string.Empty;

    /// <summary>A short human summary - what changed, or what was removed.</summary>
    public string Details { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public static class AuditEntities
{
    public const string SoapNote = "SoapNote";

    /// <summary>A diagnostic order — released while its visit still owed money.</summary>
    public const string LabOrder = "LabOrder";

    public const string Patient = "Patient";

    /// <summary>A staff login account — who changed their own password.</summary>
    public const string UserAccount = "User";
    public const string DoctorDayOff = "DoctorDayOff";

    /// <summary>A service charge on a visit — taken off after money had been collected against it.</summary>
    public const string VisitCharge = "VisitCharge";
    public const string LabOrderImage = "LabOrderImage";
}

public static class AuditActions
{
    public const string Created = "Created";

    /// <summary>A rule was waived deliberately, by somebody entitled to waive it.</summary>
    public const string Overridden = "Overridden";

    public const string Updated = "Updated";
    public const string Deleted = "Deleted";
}
