using ProCreateApi.Data;
using ProCreateApi.Services.Audit;
using ProCreateApi.Services.Billing;
using ProCreateApi.Services.Auth;
using ProCreateApi.Services.Lab;
using ProCreateApi.Services.Search;
using ProCreateApi.Services.Inventory;
using ProCreateApi.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace ProCreateApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class LabController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly InventoryLedger _ledger;
    private readonly AuditTrail _audit;

    public LabController(AppDbContext db, InventoryLedger ledger, AuditTrail audit)
    {
        _db = db;
        _ledger = ledger;
        _audit = audit;
    }

    public record CancelOrderRequest(string? Reason);

    /// <summary>Statuses past which an order is no longer cancellable.</summary>
    private static readonly HashSet<string> SettledStatuses =
        new(StringComparer.OrdinalIgnoreCase) { "Completed", "Released", "Cancelled" };

    /// <summary>
    /// The lab departments the signed-in user may work in. An empty list means
    /// no restriction (every department) — built-in roles and custom roles that
    /// name no departments are unrestricted; a custom role scoped to, say,
    /// Imaging returns just that.
    /// </summary>
    private async Task<List<string>> AllowedDepartmentsAsync()
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
            return new();

        var roleId = await _db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.CustomRoleId)
            .FirstOrDefaultAsync();

        if (roleId is null) return new();

        var role = await _db.CustomRoles.FindAsync(roleId.Value);
        return role?.LabCategoryList() ?? new();
    }

    [HttpGet("tests")]
    public async Task<IActionResult> GetTests([FromQuery] bool includeInactive = false)
    {
        var query = _db.LabTests.Include(t => t.Category).Include(t => t.Parameters).AsQueryable();
        if (!includeInactive) query = query.Where(t => t.IsActive);

        var tests = await query.ToListAsync();
        return Ok(tests);
    }

    [HttpGet("categories")]
    public async Task<IActionResult> GetCategories([FromQuery] string? department)
    {
        // Retired tests are filtered in the include: a category that empties
        // out is then dropped so the picker does not show a bare heading.
        var query = _db.TestCategories
            .Include(c => c.Tests.Where(t => t.IsActive))
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(department))
            query = query.Where(c => c.Department == department);

        var cats = await query.OrderBy(c => c.Id).ToListAsync();
        return Ok(cats.Where(c => c.Tests.Count > 0));
    }

    // ----------------------------------------------------------
    // Test panels — reusable sets of tests ordered together
    // ----------------------------------------------------------

    /// <summary>
    /// The predefined panels (APE, Pre-Employment, and so on), each with its
    /// member tests. Applying a panel at order time selects these tests, which
    /// can still be added to or removed from before the order is placed.
    /// </summary>
    [HttpGet("panels")]
    public async Task<IActionResult> GetPanels([FromQuery] bool includeInactive = false)
    {
        var query = _db.TestPanels
            .Include(p => p.Items).ThenInclude(i => i.LabTest)
            .AsQueryable();
        if (!includeInactive)
            query = query.Where(p => p.IsActive);

        var panels = await query.OrderBy(p => p.Name).ToListAsync();
        var data = panels.Select(p => new
        {
            p.Id,
            p.Code,
            p.Name,
            p.Description,
            p.IsActive,
            testIds = p.Items.Select(i => i.LabTestId).ToList(),
            tests = p.Items
                .OrderBy(i => i.LabTest.Name)
                .Select(i => new { i.LabTest.Id, i.LabTest.Code, i.LabTest.Name, i.LabTest.Price })
                .ToList(),
            totalPrice = p.Items.Sum(i => i.LabTest.Price)
        });
        return Ok(data);
    }

    [HttpPost("panels")]
    [Microsoft.AspNetCore.Authorization.Authorize(Roles = Roles.Administrative)]
    public async Task<IActionResult> CreatePanel([FromBody] PanelRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "A panel needs a name." });

        var panel = new TestPanel
        {
            Code = (req.Code ?? string.Empty).Trim(),
            Name = req.Name.Trim(),
            Description = (req.Description ?? string.Empty).Trim(),
            IsActive = req.IsActive,
            Items = DistinctItems(req.TestIds)
        };
        _db.TestPanels.Add(panel);
        await _db.SaveChangesAsync();
        return Ok(new { panel.Id });
    }

    [HttpPut("panels/{id}")]
    [Microsoft.AspNetCore.Authorization.Authorize(Roles = Roles.Administrative)]
    public async Task<IActionResult> UpdatePanel(int id, [FromBody] PanelRequest req)
    {
        var panel = await _db.TestPanels.Include(p => p.Items).FirstOrDefaultAsync(p => p.Id == id);
        if (panel is null) return NotFound();
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { message = "A panel needs a name." });

        panel.Code = (req.Code ?? string.Empty).Trim();
        panel.Name = req.Name.Trim();
        panel.Description = (req.Description ?? string.Empty).Trim();
        panel.IsActive = req.IsActive;

        // Replace membership wholesale — simplest and the set is small.
        _db.TestPanelItems.RemoveRange(panel.Items);
        panel.Items = DistinctItems(req.TestIds);
        await _db.SaveChangesAsync();
        return Ok(new { panel.Id });
    }

    [HttpDelete("panels/{id}")]
    [Microsoft.AspNetCore.Authorization.Authorize(Roles = Roles.Administrative)]
    public async Task<IActionResult> DeletePanel(int id)
    {
        var panel = await _db.TestPanels.FindAsync(id);
        if (panel is null) return NotFound();
        _db.TestPanels.Remove(panel);
        await _db.SaveChangesAsync();
        return Ok(new { message = "Panel deleted" });
    }

    /// <summary>Membership rows for the given test ids, de-duplicated.</summary>
    private static List<TestPanelItem> DistinctItems(List<int>? testIds) =>
        (testIds ?? new List<int>())
            .Distinct()
            .Select(tid => new TestPanelItem { LabTestId = tid })
            .ToList();

    /// <summary>The department tabs, with a live order count for each.</summary>
    [HttpGet("departments")]
    public async Task<IActionResult> GetDepartments()
    {
        var counts = await _db.LabOrders
            .GroupBy(o => o.LabTest.Category.Department)
            .Select(g => new { department = g.Key, count = g.Count() })
            .ToListAsync();

        // A role scoped to specific departments only sees those tabs.
        var allowed = await AllowedDepartmentsAsync();
        var departments = allowed.Count == 0
            ? Departments.All
            : Departments.All.Where(allowed.Contains).ToArray();

        var data = departments.Select(d => new
        {
            name = d,
            count = counts.FirstOrDefault(c => c.department == d)?.count ?? 0
        });
        return Ok(data);
    }

    /// <summary>
    /// Orders for one department tab. <paramref name="status"/> takes the stored
    /// status ("Ordered", "Collected", ...) or the stage label the console shows
    /// ("Pending", "In Progress", ...) — see <see cref="StatusesForStage"/>.
    /// </summary>
    [HttpGet("orders")]
    public async Task<IActionResult> GetOrders(
        [FromQuery] string? status,
        [FromQuery] string? department,
        [FromQuery] string? search)
    {
        var query = _db.LabOrders
            .Include(o => o.Visit).ThenInclude(v => v.Patient)
            .Include(o => o.LabTest).ThenInclude(t => t.Category)
            .Include(o => o.LabTest).ThenInclude(t => t.Parameters)
            .Include(o => o.Results)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(department))
            query = query.Where(o => o.LabTest.Category.Department == department);

        // A department-scoped role never sees orders outside its departments,
        // even if it asks for one directly.
        var allowed = await AllowedDepartmentsAsync();
        if (allowed.Count > 0)
            query = query.Where(o => allowed.Contains(o.LabTest.Category.Department));

        if (!string.IsNullOrWhiteSpace(status))
        {
            // The stage labels mean different statuses per department - the
            // laboratory has no reading step, so its In Progress covers
            // encoded work too. See LabStages.
            var wanted = LabStages.StatusesFor(status, department);
            query = query.Where(o => wanted.Contains(o.Status));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            foreach (var token in SearchTerms.Tokenize(search))
            {
                var term = SearchTerms.Pattern(token);
                query = query.Where(o =>
                    EF.Functions.Like(o.SpecimenBarcode.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(o.LabTest.Name.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(o.LabTest.Code.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(o.Visit.VisitCode.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(o.Visit.Patient.PatientCode.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(o.Visit.Patient.FirstName.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(o.Visit.Patient.MiddleName.ToLower(), term, SearchTerms.Escape) ||
                    EF.Functions.Like(o.Visit.Patient.LastName.ToLower(), term, SearchTerms.Escape));
            }
        }

        // Patients read in alphabetical order, surname first, with each
        // patient's own orders newest first underneath. Sorted on the stored
        // name parts rather than on the formatted label, so a compound surname
        // ("Dela Cruz") sorts as the one name it is.
        var orders = await query
            .OrderBy(o => o.Visit.Patient.LastName)
            .ThenBy(o => o.Visit.Patient.FirstName)
            .ThenByDescending(o => o.Id)
            .ToListAsync();

        var data = orders.Select(o => new
        {
            o.Id,
            orderCode = OrderCode(o),
            visitCode = o.Visit.VisitCode,
            patientId = o.Visit.PatientId,
            // "Dela Cruz, Juan" - the form the consoles list patients under.
            // The parts come through beside it so the client sorts and groups
            // on the fields rather than on the label.
            patientName = PatientNames.Listing(o.Visit.Patient),
            patientFirstName = o.Visit.Patient.FirstName,
            patientLastName = o.Visit.Patient.LastName,
            patientCode = o.Visit.Patient.PatientCode,
            testName = o.LabTest.Name,
            testCode = o.LabTest.Code,
            department = o.LabTest.Category.Department,
            categoryName = o.LabTest.Category.Name,
            o.SpecimenBarcode,
            o.Status,
            stage = LabStages.For(o.Status, o.LabTest.Category.Department),
            o.IsAbnormal,
            resultKind = o.LabTest.Parameters.Count > 0 ? "parameters" : "narrative",
            // Whether this study files images, and how many it already has.
            allowsImages = LabImaging.Allows(
                o.LabTest.Category.Department, o.LabTest.Name, o.LabTest.Code),
            orderedDate = o.Visit.VisitDate,
            collectedDate = o.CollectedAt,
            releasedDate = o.ReleasedAt
        });
        return Ok(data);
    }

    /// <summary>
    /// The stage filters one department's console offers, in tab order.
    ///
    /// Served rather than hard-coded in the client so the laboratory's missing
    /// reading step is decided in one place, by the same code that maps a
    /// status to a stage.
    /// </summary>
    [HttpGet("stages")]
    public IActionResult GetStages([FromQuery] string? department) =>
        Ok(new
        {
            department,
            stages = LabStages.FiltersFor(department),
            defaultStage = LabStages.DefaultFilter,
            hasReadingStage = LabStages.HasReadingStage(department)
        });

    /// <summary>
    /// Human-facing order number: department prefix, order date, sequence.
    /// Built from stored fields so it is stable without another column.
    /// </summary>
    private static string OrderCode(LabOrder o)
    {
        var prefix = o.LabTest.Category.Department switch
        {
            Departments.Imaging => "XR",
            Departments.Ultrasound => "US",
            Departments.HeartStation => "HS",
            _ => "LAB"
        };
        return $"{prefix}-{o.Visit.VisitDate:yyyyMMdd}-{o.Id:D4}";
    }

    [HttpGet("orders/{id}")]
    public async Task<IActionResult> GetOrder(int id)
    {
        var order = await _db.LabOrders
            .Include(o => o.Visit).ThenInclude(v => v.Patient)
            .Include(o => o.LabTest).ThenInclude(t => t.Category)
            .Include(o => o.LabTest).ThenInclude(t => t.Parameters)
            .Include(o => o.Results).ThenInclude(r => r.TestParameter)
            .FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        static decimal? ParseNullable(string? s) => decimal.TryParse(s, out var d) ? d : (decimal?)null;

        var patient = order.Visit.Patient;
        var result = new
        {
            order.Id,
            orderCode = OrderCode(order),
            visitCode = order.Visit.VisitCode,
            testName = order.LabTest.Name,
            testCode = order.LabTest.Code,
            department = order.LabTest.Category.Department,
            categoryName = order.LabTest.Category.Name,
            specimen = order.LabTest.Specimen,
            method = order.LabTest.Method,
            order.Status,
            stage = LabStages.For(order.Status, order.LabTest.Category.Department),
            order.SpecimenBarcode,
            order.NarrativeFindings,
            order.BodyPartExamined,
            order.ClinicalData,
            order.Impressions,
            order.ReportRemarks,
            order.IsAbnormal,
            order.ResultedBy,
            requestedBy = order.Visit.ReferringPhysician,

            // The reading pages need the patient banner without a second call.
            patient = new
            {
                id = patient.Id,
                patientCode = patient.PatientCode,
                name = PatientNames.Listing(patient),
                firstName = patient.FirstName,
                lastName = patient.LastName,
                patient.Gender,
                patient.DateOfBirth,
                age = AgeOn(patient.DateOfBirth, DateTime.Today)
            },
            patientName = PatientNames.Listing(patient),

            orderedDate = order.Visit.VisitDate,
            order.CollectedAt,
            order.ProcessedAt,
            order.ReleasedAt,
            order.ChargedAmount,

            // What the console needs to know before offering Release. The
            // reading screen never showed money at all, so whoever released a
            // result had no way of telling whether it had been paid for.
            //
            // This test's own standing is what the gate reads; the visit's is
            // here too, because "paid for, but the visit still owes for the
            // other two tests" is worth seeing before you hand a sheet over.
            payment = new
            {
                charged = order.ChargedAmount,
                paid = order.AmountPaid,
                balance = PaymentAllocator.BalanceOf(order),
                settled = PaymentAllocator.IsPaidFor(order),

                visit = new
                {
                    status = order.Visit.PaymentStatus,
                    total = order.Visit.TotalAmount,
                    paid = order.Visit.AmountPaid,
                    credit = order.Visit.UnallocatedCredit,
                    balance = VisitCharges.Balance(order.Visit),
                    settled = VisitCharges.IsSettled(order.Visit)
                }
            },

            // A study with no parameters is written up in prose instead.
            resultKind = order.LabTest.Parameters.Count > 0 ? "parameters" : "narrative",

            // Imaging and Heart Station studies file pictures, and so do the
            // two laboratory studies that produce one. See LabImaging.
            allowsImages = LabImaging.Allows(
                order.LabTest.Category.Department, order.LabTest.Name, order.LabTest.Code),
            images = await ImagePayloadAsync(order.Id),
            parameters = order.LabTest.Parameters.Select(p =>
            {
                var existing = order.Results.FirstOrDefault(r => r.TestParameterId == p.Id);
                return new
                {
                    id = p.Id,
                    parameterName = p.Name,
                    // The heading this reading is filed under, and the
                    // readings offered for it. Both are set on the service, so
                    // entry groups the sheet and offers the words the clinic
                    // uses rather than asking for them to be typed afresh.
                    displayCategory = p.DisplayCategory,
                    options = p.OptionList(),
                    unit = p.Unit,
                    referenceRangeMin = ParseNullable(p.NormalMin),
                    referenceRangeMax = ParseNullable(p.NormalMax),
                    referenceRangeText = p.ReferenceRange,
                    value = existing?.Value ?? "",
                    flag = existing?.Flag ?? ""
                };
            })
        };
        return Ok(result);
    }

    /// <summary>Whole years elapsed, counting the birthday that has not come round yet.</summary>
    internal static int AgeOn(DateTime dateOfBirth, DateTime asOf)
    {
        var age = asOf.Year - dateOfBirth.Year;
        if (asOf < dateOfBirth.AddYears(age)) age--;
        return age < 0 ? 0 : age;
    }

    /// <summary>
    /// Cancels one diagnostic order and puts its supplies back.
    ///
    /// Ordering a test draws down whatever the test consumes, so cancelling
    /// one has to give it back, or the shelf count drifts every time a
    /// patient changes their mind. The return is worked out from the test's
    /// recipe, the same figures the deduction used, and written to the ledger
    /// as Auto-Return movements against this order — the deduction and its
    /// reversal then read as the pair they are.
    ///
    /// An order whose results are already out cannot be cancelled: the work
    /// has been done, the supplies really were used, and the result is on the
    /// patient's chart.
    /// </summary>
    [HttpPost("orders/{id}/cancel")]
    public async Task<IActionResult> CancelOrder(int id, [FromBody] CancelOrderRequest? request)
    {
        var order = await _db.LabOrders
            .Include(o => o.LabTest)
            .Include(o => o.Visit)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order is null) return NotFound();

        if (SettledStatuses.Contains(order.Status) || order.ReleasedAt is not null)
        {
            return Conflict(new
            {
                message = order.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase)
                    ? "That order is already cancelled."
                    : "That order's results are already out, so it can no longer be cancelled."
            });
        }

        var performedBy = User.Identity?.Name ?? "system";
        var reference = order.SpecimenBarcode.Length > 0
            ? order.SpecimenBarcode
            : $"LAB-{order.Id}";

        var recipe = await _db.TestInventoryItems
            .Include(r => r.InventoryItem)
            .Where(r => r.LabTestId == order.LabTestId)
            .ToListAsync();

        var returned = 0;
        foreach (var line in recipe)
        {
            if (line.InventoryItem is null || !line.InventoryItem.IsActive) continue;

            var movement = _ledger.Return(
                line.InventoryItem, line.Quantity,
                $"{order.LabTest.Name} cancelled", reference, performedBy);

            if (movement is not null) returned++;
        }

        order.Status = "Cancelled";
        order.CancelledAt = DateTime.UtcNow;
        order.CancelledBy = performedBy;
        order.CancelReason = request?.Reason?.Trim() ?? string.Empty;

        // A cancelled test is not charged for. It used to stay on the visit's
        // total, so the patient still owed for work that was never done — and
        // the balance that the release gate reads would have been wrong.
        // Both kinds of charge, fetched rather than navigated: the visit was
        // loaded through the order, so its service charges are not on it.
        var siblings = await _db.LabOrders.Where(o => o.VisitId == order.VisitId).ToListAsync();
        var services = await _db.VisitCharges.Where(c => c.VisitId == order.VisitId).ToListAsync();
        VisitCharges.Recompute(
            order.Visit, siblings.Cast<IChargeLine>().Concat(services).ToList());

        await _db.SaveChangesAsync();

        return Ok(new
        {
            order.Id, order.Status, order.CancelledAt, order.CancelledBy, order.CancelReason,
            itemsReturned = returned,
            visitTotal = order.Visit.TotalAmount,
            paymentStatus = order.Visit.PaymentStatus
        });
    }

    [HttpPost("orders/{id}/collect")]
    public async Task<IActionResult> CollectSpecimen(int id)
    {
        var order = await _db.LabOrders
            .Include(o => o.Visit)
            .FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        // Starting the work is itself proof the patient is here, so a study
        // that was only booked becomes chargeable now even if nobody moved
        // the appointment on. Without this the scan would be performed, read
        // and released while the visit still said it was owed nothing.
        var wasBooked = order.IsBooked;

        order.Status = "Collected";
        order.CollectedAt = DateTime.UtcNow;

        if (wasBooked)
        {
            var siblings = await _db.LabOrders.Where(o => o.VisitId == order.VisitId).ToListAsync();
            var services = await _db.VisitCharges.Where(c => c.VisitId == order.VisitId).ToListAsync();
            VisitCharges.Recompute(
                order.Visit, siblings.Cast<IChargeLine>().Concat(services).ToList());
        }

        await _db.SaveChangesAsync();
        return Ok(order);
    }

    [HttpPost("orders/{id}/results")]
    public async Task<IActionResult> EncodeResults(int id, [FromBody] EncodeResultsRequest request)
    {
        var order = await _db.LabOrders
            .Include(o => o.LabTest).ThenInclude(t => t.Parameters)
            .Include(o => o.Results)
            .FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        _db.LabResults.RemoveRange(order.Results);
        foreach (var entry in request.Results ?? new List<ResultEntry>())
        {
            var param = order.LabTest.Parameters.FirstOrDefault(p => p.Id == entry.ParameterId);
            string flag = "Normal";
            if (param != null && double.TryParse(entry.Value, out var val))
            {
                if (double.TryParse(param.NormalMin, out var min) && val < min) flag = "Low";
                else if (double.TryParse(param.NormalMax, out var max) && val > max) flag = "High";
            }
            _db.LabResults.Add(new LabResult
            {
                LabOrderId = id,
                TestParameterId = entry.ParameterId,
                Value = entry.Value,
                Flag = flag,
                Remarks = entry.Remarks
            });
        }
        // Narrative studies carry no parameters, so the write-up and the
        // reader's abnormal flag are what actually gets saved for them.
        order.NarrativeFindings = request.NarrativeFindings ?? string.Empty;
        order.BodyPartExamined = request.BodyPartExamined ?? string.Empty;
        order.ClinicalData = request.ClinicalData ?? string.Empty;
        order.Impressions = request.Impressions ?? string.Empty;
        order.ReportRemarks = request.ReportRemarks ?? string.Empty;
        order.IsAbnormal = request.IsAbnormal;
        order.ResultedBy = request.ResultedBy ?? string.Empty;

        // The stored status is the same for every department: the reading has
        // been encoded and the result is not out yet. What differs is what the
        // consoles call it - a laboratory order reads as In Progress from here
        // until it is released, an imaging or heart-station one as For Reading,
        // because those studies are read by a physician afterwards. See
        // LabStages; nothing here completes an order, which only Release does.
        order.Status = "Resulted";
        order.ProcessedAt = DateTime.UtcNow;

        // Images already filed against this order are untouched by a re-save:
        // they live in their own rows and are never cleared here.
        await _db.SaveChangesAsync();

        var department = order.LabTest.Category?.Department;
        return Ok(new
        {
            message = "Results saved",
            order.Status,
            stage = LabStages.For(order.Status, department)
        });
    }

    // ----------------------------------------------------------
    // Images filed against an order
    // ----------------------------------------------------------

    /// <summary>
    /// The images on an order - metadata only. The bytes come back one at a
    /// time from the endpoint below, which is the only way out of the system:
    /// nothing is written to a public path or served without a token.
    /// </summary>
    private async Task<List<object>> ImagePayloadAsync(int orderId) =>
        (await _db.LabOrderImages
            .Where(i => i.LabOrderId == orderId)
            .OrderBy(i => i.UploadedAt).ThenBy(i => i.Id)
            .Select(i => new
            {
                i.Id, i.FileName, i.ContentType, i.SizeBytes,
                i.Caption, i.UploadedBy, i.UploadedAt
            })
            .ToListAsync())
        .Cast<object>()
        .ToList();

    [HttpGet("orders/{id:int}/images")]
    public async Task<IActionResult> GetOrderImages(int id)
    {
        var order = await LoadOrderForImagesAsync(id);
        if (order is null) return NotFound(new { message = "Order not found." });
        if (!await MayWorkInDepartmentAsync(order)) return Forbid();

        return Ok(new { data = await ImagePayloadAsync(id) });
    }

    /// <summary>
    /// Files one image against an order.
    ///
    /// JPG/JPEG and PNG only, checked here as well as in the picker - a client
    /// can be asked nicely for an image and send anything. The patient is read
    /// off the order rather than taken from the request, so an image cannot be
    /// filed under somebody else's chart however the call is made.
    /// </summary>
    [HttpPost("orders/{id:int}/images")]
    [RequestSizeLimit(LabImaging.MaxBytes + 1024 * 64)]
    public async Task<IActionResult> UploadOrderImage(
        int id, [FromForm] IFormFile? file, [FromForm] string? caption)
    {
        var order = await LoadOrderForImagesAsync(id);
        if (order is null) return NotFound(new { message = "Order not found." });
        if (!await MayWorkInDepartmentAsync(order)) return Forbid();

        if (!LabImaging.Allows(order.LabTest.Category.Department, order.LabTest.Name, order.LabTest.Code))
            return BadRequest(new { message = "This study does not file images." });

        if (order.Status.Equals("Released", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "This result is released and can no longer be changed." });

        if (file is null || file.Length == 0)
            return BadRequest(new { message = "No image was uploaded." });

        if (!LabImaging.IsAcceptedImage(file.ContentType, file.FileName))
            return BadRequest(new { message = "Only JPG, JPEG or PNG images can be uploaded." });

        if (file.Length > LabImaging.MaxBytes)
            return BadRequest(new
            {
                message = $"The image is larger than the {LabImaging.MaxBytes / (1024 * 1024)} MB limit."
            });

        var contentType = LabImaging.NormaliseContentType(file.ContentType, file.FileName);
        if (contentType.Length == 0)
            return BadRequest(new { message = "Only JPG, JPEG or PNG images can be uploaded." });

        using var buffer = new MemoryStream();
        await file.CopyToAsync(buffer);

        var image = new LabOrderImage
        {
            LabOrderId = order.Id,
            PatientId = order.Visit.PatientId,
            FileName = Path.GetFileName(file.FileName),
            ContentType = contentType,
            SizeBytes = file.Length,
            Caption = (caption ?? string.Empty).Trim(),
            UploadedBy = User.DisplayName(),
            UploadedByUserId = User.Id(),
            Content = buffer.ToArray()
        };

        _db.LabOrderImages.Add(image);
        await _db.SaveChangesAsync();

        return Ok(new
        {
            image.Id, image.FileName, image.ContentType, image.SizeBytes,
            image.Caption, image.UploadedBy, image.UploadedAt
        });
    }

    /// <summary>
    /// Streams one image back, inline. The order is part of the lookup, so an
    /// image id belonging to another order - or another patient - simply is
    /// not found rather than being served under the wrong chart.
    /// </summary>
    [HttpGet("orders/{id:int}/images/{imageId:int}")]
    public async Task<IActionResult> GetOrderImage(int id, int imageId)
    {
        var order = await LoadOrderForImagesAsync(id);
        if (order is null) return NotFound();
        if (!await MayWorkInDepartmentAsync(order)) return Forbid();

        var image = await _db.LabOrderImages
            .FirstOrDefaultAsync(i => i.Id == imageId
                                   && i.LabOrderId == id
                                   && i.PatientId == order.Visit.PatientId);
        if (image is null) return NotFound();

        Response.Headers.ContentDisposition = $"inline; filename=\"{image.FileName}\"";
        return File(image.Content, image.ContentType);
    }

    [HttpDelete("orders/{id:int}/images/{imageId:int}")]
    public async Task<IActionResult> DeleteOrderImage(int id, int imageId)
    {
        var order = await LoadOrderForImagesAsync(id);
        if (order is null) return NotFound();
        if (!await MayWorkInDepartmentAsync(order)) return Forbid();

        if (order.Status.Equals("Released", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "This result is released and can no longer be changed." });

        var image = await _db.LabOrderImages
            .FirstOrDefaultAsync(i => i.Id == imageId
                                   && i.LabOrderId == id
                                   && i.PatientId == order.Visit.PatientId);
        if (image is null) return NotFound();

        _audit.Record(User, AuditEntities.LabOrderImage, image.Id, AuditActions.Deleted,
            $"Image \"{image.FileName}\" removed from order {OrderCode(order)}.",
            order.Visit.PatientId);

        _db.LabOrderImages.Remove(image);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    private Task<LabOrder?> LoadOrderForImagesAsync(int id) =>
        _db.LabOrders
            .Include(o => o.Visit)
            .Include(o => o.LabTest).ThenInclude(t => t.Category)
            .FirstOrDefaultAsync(o => o.Id == id);

    /// <summary>
    /// Whether the signed-in account may touch this order at all - the same
    /// department scoping the lists use, applied to a single order.
    /// </summary>
    private async Task<bool> MayWorkInDepartmentAsync(LabOrder order)
    {
        var allowed = await AllowedDepartmentsAsync();
        return allowed.Count == 0 || allowed.Contains(order.LabTest.Category.Department);
    }

    public record ReleaseRequest(string? OverrideReason);

    /// <summary>
    /// Releases a result to the patient record, which is the point at which it
    /// becomes the clinic's official answer: the sheet can be printed, emailed
    /// and read on the portal, and nothing on the order can be changed again.
    ///
    /// It is refused while <em>this test</em> still owes money. The visit's
    /// standing is not the question: a patient who has paid for their CBC but
    /// not yet for the ultrasound on the same visit should get the CBC, and
    /// gating on the visit either held both back or let both go. That is the
    /// whole of the control — the official sheet does not exist before
    /// release, and every delivery route asks for a released order — so this
    /// one check is what stands between work done and work paid for.
    ///
    /// A clinic administrator may release anyway by giving a reason, because a
    /// hard refusal with no way past it would be worked around within a day:
    /// charity cases, staff, an HMO settling monthly and a card terminal that
    /// is down are all ordinary. The reason is written to the audit trail, so
    /// a waiver is a decision somebody owns rather than a hole.
    /// </summary>
    [HttpPost("orders/{id}/release")]
    public async Task<IActionResult> ReleaseResult(int id, [FromBody] ReleaseRequest? request)
    {
        var order = await _db.LabOrders
            .Include(o => o.Visit)
            .Include(o => o.LabTest)
            .FirstOrDefaultAsync(o => o.Id == id);

        if (order is null) return NotFound();

        if (order.Status.Equals("Cancelled", StringComparison.OrdinalIgnoreCase))
            return Conflict(new { message = "That order was cancelled and cannot be released." });

        if (order.ReleasedAt is not null)
            return Conflict(new { message = "That result has already been released." });

        var visit = order.Visit;
        var balance = PaymentAllocator.BalanceOf(order);
        var reason = request?.OverrideReason?.Trim() ?? string.Empty;

        if (!PaymentAllocator.IsPaidFor(order))
        {
            if (!User.Is(Roles.Admin))
            {
                return Conflict(new
                {
                    message = $"{order.LabTest.Name} still owes {balance:N2} on {visit.VisitCode}. "
                            + "Take the payment at the cashier first, or ask an administrator to release it anyway.",
                    requiresPayment = true,
                    balance,
                    visitBalance = VisitCharges.Balance(visit),
                    visit.VisitCode,
                    visit.PaymentStatus
                });
            }

            if (reason.Length == 0)
            {
                return Conflict(new
                {
                    message = $"{order.LabTest.Name} still owes {balance:N2} on {visit.VisitCode}. "
                            + "Give a reason to release it unpaid.",
                    requiresPayment = true,
                    requiresReason = true,
                    balance,
                    visitBalance = VisitCharges.Balance(visit),
                    visit.VisitCode,
                    visit.PaymentStatus
                });
            }

            _audit.Record(User, AuditEntities.LabOrder, order.Id, AuditActions.Overridden,
                $"Released {order.LabTest.Name} on {visit.VisitCode} with {balance:N2} outstanding on the test "
                + $"({VisitCharges.Balance(visit):N2} on the visit). Reason: {reason}",
                visit.PatientId);
        }

        order.Status = "Released";
        order.ReleasedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return Ok(new
        {
            order.Id,
            order.Status,
            order.ReleasedAt,
            releasedWithBalance = balance > 0 ? balance : 0
        });
    }

    [HttpGet("orders/{id}/qr")]
    public async Task<IActionResult> GetQrCode(int id)
    {
        var order = await _db.LabOrders.Include(o => o.Visit).ThenInclude(v => v.Patient).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        using var qrGenerator = new QRCoder.QRCodeGenerator();
        var qrData = qrGenerator.CreateQrCode($"PRO-CREATE|ORDER:{id}|PATIENT:{order.Visit.PatientId}|BARCODE:{order.SpecimenBarcode}", QRCoder.QRCodeGenerator.ECCLevel.Q);
        var qrCode = new QRCoder.PngByteQRCode(qrData);
        var qrBytes = qrCode.GetGraphic(10);
        return File(qrBytes, "image/png");
    }
}

public record PanelRequest(string Code, string Name, string? Description, bool IsActive, List<int> TestIds);

public record ResultEntry(int ParameterId, string Value, string? Remarks);

public record EncodeResultsRequest(
    List<ResultEntry>? Results,
    string? Remarks,
    string? NarrativeFindings,
    bool IsAbnormal,
    string? ResultedBy,
    // A measured test leaves these null and loses nothing. A read study -
    // imaging, ultrasound, heart station - fills them, and they are what the
    // report sheet prints around the findings.
    string? BodyPartExamined = null,
    string? ClinicalData = null,
    string? Impressions = null,
    string? ReportRemarks = null);
