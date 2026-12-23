using ProCreateApi.Data;
using ProCreateApi.Services.Appointments;
using ProCreateApi.Services.Audit;
using ProCreateApi.Services.Auth;
using ProCreateApi.Services.Scheduling;
using ProCreateApi.Services.Clinic;
using ProCreateApi.Services.Inventory;
using ProCreateApi.Services.Pdf;
using ProCreateApi.Services.Email;
using ProCreateApi.Services.Lis;
using ProCreateApi.Services.Locations;
using ProCreateApi.Services.Queue;
using ProCreateApi.Services.Sso;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.IdentityModel.Tokens;
using System.Text;

// The app's DateTimes are naive clinic-local values (as they were under SQLite),
// so keep Npgsql mapping them to "timestamp without time zone" instead of
// enforcing UTC-kind. Must run before any Npgsql type mapping is built, and must
// match AppDbContextFactory so the migration and runtime agree on the type.
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var builder = WebApplication.CreateBuilder(args);

// Render (and most PaaS) assign the listening port through $PORT. Bind to it
// when present; locally this is unset and launchSettings decides the port.
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// LIS integration services
var lisSettings = builder.Configuration.GetSection("Lis").Get<LisSettings>() ?? new LisSettings();
builder.Services.AddSingleton(lisSettings);
builder.Services.AddSingleton<Hl7Builder>();
builder.Services.AddSingleton<MllpClient>();
builder.Services.AddScoped<ILisService, LisService>();
builder.Services.AddHostedService<MllpServer>();

// Address reference data (PSGC) with in-memory caching and an offline fallback.
var psgcOptions = builder.Configuration.GetSection("Psgc").Get<PsgcOptions>() ?? new PsgcOptions();
builder.Services.AddSingleton(psgcOptions);
builder.Services.AddSingleton<PsgcStatus>();
builder.Services.AddMemoryCache();
builder.Services.AddHttpClient<ILocationService, PsgcLocationService>(client =>
{
    // Trailing slash matters: relative paths are resolved against it.
    client.BaseAddress = new Uri(psgcOptions.BaseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(psgcOptions.TimeoutSeconds + 2);
});

// Outgoing result emails. Blank settings are valid: sending is refused with a
// clear message rather than silently doing nothing.
var emailSettings = builder.Configuration.GetSection("Email").Get<EmailSettings>() ?? new EmailSettings();
builder.Services.AddSingleton(emailSettings);
builder.Services.AddScoped<IEmailSender, EmailSender>();

// Shared by the front-desk and patient booking paths so both enforce the
// same idea of a full block.
builder.Services.AddScoped<BatchBooking>();
builder.Services.AddScoped<ProcedureOrdering>();

// When a doctor is away - a whole date, or a window of one. Shared for the
// same reason: the desk and the portal must agree on who is available.
builder.Services.AddScoped<DoctorAvailability>();

// Who changed which clinical record. Staged on the context by the controller
// that made the change, so the entry and the change commit together.
builder.Services.AddScoped<AuditTrail>();

builder.Services.AddScoped<QueueAllocator>();

// Clinic letterhead details for result sheets (printed, previewed, emailed).
var clinicSettings = builder.Configuration.GetSection("Clinic").Get<ClinicSettings>() ?? new ClinicSettings();
builder.Services.AddSingleton(clinicSettings);

// Renders result sheets to PDF for emailed results.
builder.Services.AddSingleton<ResultSheetPdf>();

// Single sign-on against an OpenID Connect provider (Authentik in front of
// Google, in this clinic). Blank settings are valid: SSO reports itself
// disabled and the sign-in screens fall back to a password.
var ssoSettings = builder.Configuration.GetSection("Sso").Get<SsoSettings>() ?? new SsoSettings();
builder.Services.AddSingleton(ssoSettings);
builder.Services.AddSingleton<OidcDiscovery>();
builder.Services.AddSingleton<SsoHandoff>();
builder.Services.AddHttpClient<OidcClient>(client => client.Timeout = TimeSpan.FromSeconds(20));

// Every sign-in route mints its session here, password or SSO alike.
builder.Services.AddScoped<TokenIssuer>();

// Records sign-in attempts (success and failure) for the login activity trail.
builder.Services.AddScoped<LoginAudit>();

// The single chokepoint for stock movements (stock-in/out, corrections, auto-deduction).
builder.Services.AddScoped<InventoryLedger>();

// Inventory alerts: the shared report feeds the endpoint, the header bell and
// the email digest. The digest is scheduled but ships disabled — see
// InventoryAlertSettings — so nothing is emailed until the clinic turns it on.
builder.Services.AddScoped<InventoryAlertService>();
var inventoryAlertSettings =
    builder.Configuration.GetSection("InventoryAlerts").Get<InventoryAlertSettings>() ?? new InventoryAlertSettings();
builder.Services.AddSingleton(inventoryAlertSettings);
builder.Services.AddScoped<InventoryAlertDigest>();
builder.Services.AddHostedService<InventoryAlertScheduler>();

// Postgres (Supabase) when a connection string is configured; SQLite otherwise,
// so local dev still runs offline with no external database. Supabase's string
// is accepted in either the postgres:// URI form or Npgsql key=value form.
var pgConnectionRaw =
    builder.Configuration.GetConnectionString("DefaultConnection")
    ?? Environment.GetEnvironmentVariable("DATABASE_URL");
var usePostgres = !string.IsNullOrWhiteSpace(pgConnectionRaw);

builder.Services.AddDbContext<AppDbContext>(opt =>
{
    if (usePostgres)
        opt.UseNpgsql(DbConnectionString.ForNpgsql(pgConnectionRaw!))
            // The seeded users hash their passwords with BCrypt inside HasData,
            // which produces a fresh value every build, so the model never matches
            // the migration snapshot. That is harmless here — the schema is fixed
            // and the hashes still verify — but EF 10 escalates it to an error that
            // aborts Migrate(). Ignore just that warning so startup can proceed.
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
    else
        opt.UseSqlite("Data Source=procreate.db");
});
builder.Services.AddControllers(opt =>
    {
        // An account still on the temporary password it was issued may change
        // that password and nothing else. Registered here rather than per
        // controller so a new endpoint is covered by existing.
        opt.Filters.Add<ProCreateApi.Services.Auth.TemporaryPasswordGate>();
    })
    .AddJsonOptions(opt =>
    {
        opt.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
        opt.JsonSerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(opt =>
    {
        opt.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"],
            ValidAudience = builder.Configuration["Jwt:Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(builder.Configuration["Jwt:Key"]!))
        };
    });

// Lock the API down by default: every endpoint requires an authenticated user
// unless it opts out with [AllowAnonymous]. Previously only the patient portal
// enforced auth server-side and every staff endpoint was reachable without a
// token — role-gating was UI-only. The fallback policy closes that hole; the
// genuinely public endpoints (sign-in, SSO, PSGC lookups, kiosk self-register,
// the queue display board) are marked [AllowAnonymous].
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// Allowed browser origins come from configuration so the deployed UI's URL can
// be set per environment (Cors:AllowedOrigins, comma-separated, or the
// Cors__AllowedOrigins env var). Local dev falls back to the dev servers.
var corsOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? "")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
if (corsOrigins.Length == 0)
    corsOrigins = new[] { "http://localhost:4200", "http://192.168.254.103:4200" };

builder.Services.AddCors(opt => opt.AddDefaultPolicy(p =>
    p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    if (usePostgres)
    {
        // Postgres (Supabase) owns its schema through EF migrations. The same
        // migration is also shipped as SQL under supabase/migrations, which the
        // Supabase GitHub integration applies on push; because that script writes
        // the __EFMigrationsHistory row, Migrate() here sees it as already done
        // and is a no-op. Either path alone creates the database.
        db.Database.Migrate();
    }
    else
    {
        // Local SQLite dev keeps the lightweight EnsureCreated path. EnsureCreated
        // leaves an existing database untouched, so columns added after it was
        // first created have to be put in by hand.
        db.Database.EnsureCreated();

        var labTestColumns = db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('LabTests')")
            .ToList();

        if (!labTestColumns.Contains("ProductId"))
            db.Database.ExecuteSqlRaw("""ALTER TABLE "LabTests" ADD COLUMN "ProductId" INTEGER NULL""");
        if (!labTestColumns.Contains("IsActive"))
            db.Database.ExecuteSqlRaw("""ALTER TABLE "LabTests" ADD COLUMN "IsActive" INTEGER NOT NULL DEFAULT 1""");

        db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_LabTests_ProductId" ON "LabTests" ("ProductId") WHERE "ProductId" IS NOT NULL""");
        // Parameters moved onto LabTest before this table ever held anything.
        db.Database.ExecuteSqlRaw("""DROP TABLE IF EXISTS "ServiceParameters" """);

        // SOAP notes were added after EnsureCreated first ran for many dev DBs,
        // so create the table by hand when it is missing.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SoapNotes" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_SoapNotes" PRIMARY KEY AUTOINCREMENT,
                "PatientId" INTEGER NOT NULL,
                "Mode" TEXT NOT NULL DEFAULT '',
                "Clinic" TEXT NOT NULL DEFAULT '',
                "NoteDate" TEXT NOT NULL,
                "ChiefComplaint" TEXT NOT NULL DEFAULT '',
                "HistoryOfPresentIllness" TEXT NOT NULL DEFAULT '',
                "ObjectiveRemarks" TEXT NOT NULL DEFAULT '',
                "Assessment" TEXT NOT NULL DEFAULT '',
                "DiagnosesJson" TEXT NOT NULL DEFAULT '',
                "Plan" TEXT NOT NULL DEFAULT '',
                "CreatedBy" TEXT NOT NULL DEFAULT '',
                "CreatedAt" TEXT NOT NULL,
                "UpdatedAt" TEXT NOT NULL,
                CONSTRAINT "FK_SoapNotes_Patients_PatientId" FOREIGN KEY ("PatientId") REFERENCES "Patients" ("Id") ON DELETE CASCADE
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_SoapNotes_PatientId" ON "SoapNotes" ("PatientId")""");

        // The files filed with a note came later still, for the same reason.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SoapAttachments" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_SoapAttachments" PRIMARY KEY AUTOINCREMENT,
                "SoapNoteId" INTEGER NOT NULL,
                "FileName" TEXT NOT NULL DEFAULT '',
                "ContentType" TEXT NOT NULL DEFAULT '',
                "SizeBytes" INTEGER NOT NULL DEFAULT 0,
                "UploadedBy" TEXT NOT NULL DEFAULT '',
                "UploadedAt" TEXT NOT NULL,
                "Content" BLOB NOT NULL,
                CONSTRAINT "FK_SoapAttachments_SoapNotes_SoapNoteId" FOREIGN KEY ("SoapNoteId") REFERENCES "SoapNotes" ("Id") ON DELETE CASCADE
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_SoapAttachments_SoapNoteId" ON "SoapAttachments" ("SoapNoteId")""");

        // Days a doctor is away and days the clinic is shut, both later again.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "DoctorDaysOff" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_DoctorDaysOff" PRIMARY KEY AUTOINCREMENT,
                "DoctorId" INTEGER NOT NULL,
                "Date" TEXT NOT NULL,
                "Reason" TEXT NOT NULL DEFAULT '',
                "CreatedAt" TEXT NOT NULL,
                CONSTRAINT "FK_DoctorDaysOff_Doctors_DoctorId" FOREIGN KEY ("DoctorId") REFERENCES "Doctors" ("Id") ON DELETE CASCADE
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_DoctorDaysOff_DoctorId_Date" ON "DoctorDaysOff" ("DoctorId", "Date")""");

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "ClinicHolidays" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_ClinicHolidays" PRIMARY KEY AUTOINCREMENT,
                "Date" TEXT NOT NULL,
                "Name" TEXT NOT NULL DEFAULT '',
                "CreatedAt" TEXT NOT NULL
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE UNIQUE INDEX IF NOT EXISTS "IX_ClinicHolidays_Date" ON "ClinicHolidays" ("Date")""");

        // Images filed against a diagnostic order, and the trail of who changed
        // which clinical record. Both came after EnsureCreated first ran.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "LabOrderImages" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_LabOrderImages" PRIMARY KEY AUTOINCREMENT,
                "LabOrderId" INTEGER NOT NULL,
                "PatientId" INTEGER NOT NULL,
                "FileName" TEXT NOT NULL DEFAULT '',
                "ContentType" TEXT NOT NULL DEFAULT '',
                "SizeBytes" INTEGER NOT NULL DEFAULT 0,
                "Caption" TEXT NOT NULL DEFAULT '',
                "UploadedBy" TEXT NOT NULL DEFAULT '',
                "UploadedByUserId" INTEGER NULL,
                "UploadedAt" TEXT NOT NULL,
                "Content" BLOB NOT NULL,
                CONSTRAINT "FK_LabOrderImages_LabOrders_LabOrderId" FOREIGN KEY ("LabOrderId") REFERENCES "LabOrders" ("Id") ON DELETE CASCADE
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_LabOrderImages_LabOrderId" ON "LabOrderImages" ("LabOrderId")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_LabOrderImages_PatientId" ON "LabOrderImages" ("PatientId")""");

        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "AuditLogs" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLogs" PRIMARY KEY AUTOINCREMENT,
                "EntityType" TEXT NOT NULL DEFAULT '',
                "EntityId" INTEGER NOT NULL DEFAULT 0,
                "PatientId" INTEGER NULL,
                "Action" TEXT NOT NULL DEFAULT '',
                "PerformedByUserId" INTEGER NULL,
                "PerformedBy" TEXT NOT NULL DEFAULT '',
                "PerformedByRole" TEXT NOT NULL DEFAULT '',
                "Details" TEXT NOT NULL DEFAULT '',
                "CreatedAt" TEXT NOT NULL
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_AuditLogs_EntityType_EntityId" ON "AuditLogs" ("EntityType", "EntityId")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_AuditLogs_CreatedAt" ON "AuditLogs" ("CreatedAt")""");

        // A doctor can now be away for part of a day, which means more than one
        // row against the same date. The old unique index would refuse the
        // second one, so it is replaced with a plain one. Existing rows are
        // untouched and still read as whole days.
        db.Database.ExecuteSqlRaw("""DROP INDEX IF EXISTS "IX_DoctorDaysOff_DoctorId_Date" """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_DoctorDaysOff_DoctorId_Date" ON "DoctorDaysOff" ("DoctorId", "Date")""");

        // Columns added to existing tables after EnsureCreated first ran.
        foreach (var (table, column, definition) in new[]
                 {
                     ("Appointments", "WaitingNote", "TEXT NOT NULL DEFAULT ''"),
                     ("LabOrders", "CancelledAt", "TEXT NULL"),
                     ("LabOrders", "CancelledBy", "TEXT NOT NULL DEFAULT ''"),
                     ("LabOrders", "CancelReason", "TEXT NOT NULL DEFAULT ''"),
                     // Who wrote a note, and whether it has since been edited.
                     ("SoapNotes", "CreatedByUserId", "INTEGER NULL"),
                     ("SoapNotes", "LastEditedAt", "TEXT NULL"),
                     ("SoapNotes", "LastEditedBy", "TEXT NOT NULL DEFAULT ''"),
                     ("SoapNotes", "LastEditedByUserId", "INTEGER NULL"),
                     // Part-day out-of-office windows. Existing rows default to
                     // the whole day, which is what they have always meant.
                     ("DoctorDaysOff", "IsAllDay", "INTEGER NOT NULL DEFAULT 1"),
                     ("DoctorDaysOff", "StartTime", "TEXT NOT NULL DEFAULT ''"),
                     ("DoctorDaysOff", "EndTime", "TEXT NOT NULL DEFAULT ''"),
                     // What a test was charged at when it was ordered. Backfilled
                     // below for orders written before the column existed.
                     ("LabOrders", "ChargedAmount", "TEXT NOT NULL DEFAULT '0.0'"),
                     // Who took the payment.
                     ("Bills", "TakenByUserId", "INTEGER NULL"),
                     ("Bills", "TakenBy", "TEXT NOT NULL DEFAULT ''"),
                     // Each test's share of what the visit has collected, and
                     // the money on a visit that no live test is carrying.
                     ("LabOrders", "AmountPaid", "TEXT NOT NULL DEFAULT '0.0'"),
                     // The rest of a radiology report. Empty is correct for
                     // every existing order, so there is nothing to backfill:
                     // a measured test has none of these, and an old study
                     // keeps everything it had in NarrativeFindings.
                     ("LabOrders", "BodyPartExamined", "TEXT NOT NULL DEFAULT ''"),
                     ("LabOrders", "ClinicalData", "TEXT NOT NULL DEFAULT ''"),
                     ("LabOrders", "Impressions", "TEXT NOT NULL DEFAULT ''"),
                     ("LabOrders", "ReportRemarks", "TEXT NOT NULL DEFAULT ''"),
                     // A receipt line against a service rather than a test.
                     ("BillItems", "VisitChargeId", "INTEGER NULL"),
                     ("Visits", "UnallocatedCredit", "TEXT NOT NULL DEFAULT '0.0'"),
                     // The heading a reading is filed under on the sheet, and
                     // the readings offered for it at entry. Empty on every
                     // existing parameter, which is right: a test set up
                     // before these existed is one ungrouped list typed by
                     // hand, and stays that way until somebody fills them in.
                     ("TestParameters", "DisplayCategory", "TEXT NOT NULL DEFAULT ''"),
                     ("TestParameters", "ResultOptions", "TEXT NOT NULL DEFAULT ''"),
                 })
        {
            var columns = db.Database
                .SqlQueryRaw<string>($"SELECT name AS Value FROM pragma_table_info('{table}')")
                .ToList();

            if (columns.Count > 0 && !columns.Contains(column))
                db.Database.ExecuteSqlRaw($"""ALTER TABLE "{table}" ADD COLUMN "{column}" {definition}""");
        }

        // Per-block service durations (minute budget) were added after
        // EnsureCreated first ran for many dev DBs — add the columns by hand.
        foreach (var table in new[] { "AppointmentBatches", "AppointmentBatchTemplates" })
        {
            var columns = db.Database
                .SqlQueryRaw<string>($"SELECT name AS Value FROM pragma_table_info('{table}')")
                .ToList();

            if (!columns.Contains("ServiceDurationsJson"))
                db.Database.ExecuteSqlRaw($"ALTER TABLE \"{table}\" ADD COLUMN \"ServiceDurationsJson\" TEXT NOT NULL DEFAULT '{{}}'");
            if (!columns.Contains("DefaultServiceMinutes"))
                db.Database.ExecuteSqlRaw($"ALTER TABLE \"{table}\" ADD COLUMN \"DefaultServiceMinutes\" INTEGER NOT NULL DEFAULT 15");
        }

        // Per-service default duration, set on the Services screen.
        var productColumns = db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Products')")
            .ToList();
        if (!productColumns.Contains("DurationMinutes"))
            db.Database.ExecuteSqlRaw("""ALTER TABLE "Products" ADD COLUMN "DurationMinutes" INTEGER NOT NULL DEFAULT 15""");

        // Per-patient duration override on a booked appointment (nullable).
        var appointmentColumns = db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM pragma_table_info('Appointments')")
            .ToList();
        if (!appointmentColumns.Contains("DurationMinutes"))
            db.Database.ExecuteSqlRaw("""ALTER TABLE "Appointments" ADD COLUMN "DurationMinutes" INTEGER NULL""");

        // Orders written before ChargedAmount existed carry nothing, which
        // would read as free work and let every old visit release unpaid. The
        // catalogue price today is the best record there is of what they were
        // charged; only rows still sitting at zero are touched, so this never
        // rewrites a charge that was actually recorded.
        //
        // SQLite holds a decimal as TEXT, so the zero this is looking for is
        // the string '0.0' and not the number 0 - comparing the two matches
        // nothing at all, since SQLite sorts every number below every string.
        // Hence the CAST: without it this runs, reports success and leaves
        // every row untouched.
        db.Database.ExecuteSqlRaw("""
            UPDATE "LabOrders"
               SET "ChargedAmount" = (
                   SELECT "Price" FROM "LabTests" WHERE "LabTests"."Id" = "LabOrders"."LabTestId"
               )
             WHERE "ChargedAmount" IS NULL
                OR CAST("ChargedAmount" AS REAL) = 0
            """);

        // What a visit owes for that is not a test: the consultation fee, a
        // procedure, anything else off the services list.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "VisitCharges" (
                "Id"            INTEGER NOT NULL CONSTRAINT "PK_VisitCharges" PRIMARY KEY AUTOINCREMENT,
                "VisitId"       INTEGER NOT NULL,
                "ProductId"     INTEGER NULL,
                "Description"   TEXT NOT NULL DEFAULT '',
                "ChargedAmount" TEXT NOT NULL DEFAULT '0.0',
                "AmountPaid"    TEXT NOT NULL DEFAULT '0.0',
                "CancelledAt"   TEXT NULL,
                "CancelledBy"   TEXT NOT NULL DEFAULT '',
                "CancelReason"  TEXT NOT NULL DEFAULT '',
                "CreatedAt"     TEXT NOT NULL DEFAULT '',
                "CreatedBy"     TEXT NOT NULL DEFAULT '',
                CONSTRAINT "FK_VisitCharges_Visits_VisitId"
                    FOREIGN KEY ("VisitId") REFERENCES "Visits" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_VisitCharges_Products_ProductId"
                    FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE SET NULL
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_VisitCharges_VisitId" ON "VisitCharges" ("VisitId")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_VisitCharges_ProductId" ON "VisitCharges" ("ProductId")""");

        // What a payment actually bought, line by line. A receipt line names
        // either a test or a service, so only one of the two ids is filled in
        // and both are nullable. EnsureCreated builds this for a fresh file;
        // an existing dev database needs it adding. VisitCharges is created
        // just above so the service foreign key has something to point at.
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "BillItems" (
                "Id"            INTEGER NOT NULL CONSTRAINT "PK_BillItems" PRIMARY KEY AUTOINCREMENT,
                "BillId"        INTEGER NOT NULL,
                "LabOrderId"    INTEGER NULL,
                "VisitChargeId" INTEGER NULL,
                "Description"   TEXT NOT NULL DEFAULT '',
                "Amount"        TEXT NOT NULL DEFAULT '0.0',
                "AmountPaid"    TEXT NOT NULL DEFAULT '0.0',
                CONSTRAINT "FK_BillItems_Bills_BillId"
                    FOREIGN KEY ("BillId") REFERENCES "Bills" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_BillItems_LabOrders_LabOrderId"
                    FOREIGN KEY ("LabOrderId") REFERENCES "LabOrders" ("Id") ON DELETE RESTRICT,
                CONSTRAINT "FK_BillItems_VisitCharges_VisitChargeId"
                    FOREIGN KEY ("VisitChargeId") REFERENCES "VisitCharges" ("Id") ON DELETE RESTRICT
            )
            """);
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_BillItems_BillId" ON "BillItems" ("BillId")""");
        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_BillItems_LabOrderId" ON "BillItems" ("LabOrderId")""");

        // A receipt line can now name a service instead of a test, which
        // means LabOrderId has to be allowed to be null. SQLite cannot relax
        // a column in place, so an existing dev database gets the table
        // rebuilt around its rows. A fresh file is already right, and the
        // check below is what keeps this from running on every start.
        var billItemsRequireAnOrder = db.Database
            .SqlQueryRaw<int>("""
                SELECT COUNT(*) AS Value FROM pragma_table_info('BillItems')
                 WHERE "name" = 'LabOrderId' AND "notnull" = 1
                """)
            .AsEnumerable()
            .FirstOrDefault();

        if (billItemsRequireAnOrder > 0)
        {
            db.Database.ExecuteSqlRaw("""
                CREATE TABLE "BillItems_rebuilt" (
                    "Id"            INTEGER NOT NULL CONSTRAINT "PK_BillItems" PRIMARY KEY AUTOINCREMENT,
                    "BillId"        INTEGER NOT NULL,
                    "LabOrderId"    INTEGER NULL,
                    "VisitChargeId" INTEGER NULL,
                    "Description"   TEXT NOT NULL DEFAULT '',
                    "Amount"        TEXT NOT NULL DEFAULT '0.0',
                    "AmountPaid"    TEXT NOT NULL DEFAULT '0.0',
                    CONSTRAINT "FK_BillItems_Bills_BillId"
                        FOREIGN KEY ("BillId") REFERENCES "Bills" ("Id") ON DELETE CASCADE,
                    CONSTRAINT "FK_BillItems_LabOrders_LabOrderId"
                        FOREIGN KEY ("LabOrderId") REFERENCES "LabOrders" ("Id") ON DELETE RESTRICT,
                    CONSTRAINT "FK_BillItems_VisitCharges_VisitChargeId"
                        FOREIGN KEY ("VisitChargeId") REFERENCES "VisitCharges" ("Id") ON DELETE RESTRICT
                )
                """);

            db.Database.ExecuteSqlRaw("""
                INSERT INTO "BillItems_rebuilt"
                    ("Id", "BillId", "LabOrderId", "VisitChargeId", "Description", "Amount", "AmountPaid")
                SELECT "Id", "BillId", "LabOrderId", NULL, "Description", "Amount", "AmountPaid"
                  FROM "BillItems"
                """);

            db.Database.ExecuteSqlRaw("""DROP TABLE "BillItems" """);
            db.Database.ExecuteSqlRaw("""ALTER TABLE "BillItems_rebuilt" RENAME TO "BillItems" """);
            db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_BillItems_BillId" ON "BillItems" ("BillId")""");
            db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_BillItems_LabOrderId" ON "BillItems" ("LabOrderId")""");
        }

        db.Database.ExecuteSqlRaw("""CREATE INDEX IF NOT EXISTS "IX_BillItems_VisitChargeId" ON "BillItems" ("VisitChargeId")""");

        // Split what each visit has already collected over its live tests,
        // oldest first - the same rule the allocator applies from here on.
        //
        // Asked once, before the update, and only run on a database where no
        // order has been allocated anything yet. Putting the same question in
        // the UPDATE's own WHERE would have it re-read rows the statement is
        // in the middle of writing, so whether a visit's second test got its
        // share would come down to SQLite's update isolation.
        var alreadyAllocated = db.Database
            .SqlQueryRaw<int>("""
                SELECT COUNT(*) AS Value FROM "LabOrders"
                 WHERE "AmountPaid" IS NOT NULL AND CAST("AmountPaid" AS REAL) <> 0
                """)
            .AsEnumerable()
            .FirstOrDefault();

        if (alreadyAllocated == 0)
        {
            // CAST everywhere: SQLite holds a decimal as TEXT, and arithmetic
            // on the strings would compare and add them as text.
            db.Database.ExecuteSqlRaw("""
                UPDATE "LabOrders"
                   SET "AmountPaid" = MAX(MIN(
                           (SELECT CAST(v."AmountPaid" AS REAL) FROM "Visits" v WHERE v."Id" = "LabOrders"."VisitId")
                         - (SELECT COALESCE(SUM(CAST(e."ChargedAmount" AS REAL)), 0)
                              FROM "LabOrders" e
                             WHERE e."VisitId" = "LabOrders"."VisitId"
                               AND e."Id" < "LabOrders"."Id"
                               AND e."CancelledAt" IS NULL
                               AND e."Status" <> 'Cancelled'),
                           CAST("LabOrders"."ChargedAmount" AS REAL)), 0)
                 WHERE "CancelledAt" IS NULL
                   AND "Status" <> 'Cancelled'
                """);

            db.Database.ExecuteSqlRaw("""
                UPDATE "Visits"
                   SET "UnallocatedCredit" = MAX(
                       CAST("AmountPaid" AS REAL)
                     - (SELECT COALESCE(SUM(CAST(o."AmountPaid" AS REAL)), 0)
                          FROM "LabOrders" o
                         WHERE o."VisitId" = "Visits"."Id"), 0)
                """);
        }
    }

    DataSeeder.SeedSampleData(db);

    // Before the reconciler, which is what gives each service its orderable
    // test: a procedure the calendar can book is no use until it is a service.
    ProcedureCatalogue.Ensure(db);
    CatalogueReconciler.Reconcile(db);

    // Last, because it needs those tests to exist: procedures that were
    // already under way when the calendar and the diagnostic console were
    // joined up never had an order raised for them, since that only happens
    // as a status changes. One idempotent pass catches them up.
    //
    // Then the same again the other way. A procedure ordered at the Cashier
    // Desk raised no booking, so it reached the diagnostic console and nothing
    // else: the Procedures calendar and the batch board never heard of the
    // patient. This gives those studies the booking they should have had.
    var procedures = scope.ServiceProvider.GetRequiredService<ProcedureOrdering>();
    await procedures.BackfillAsync();
    await procedures.BackfillBookingsAsync();
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Unauthenticated liveness probe for the host's health check.
app.MapGet("/health", () => Results.Ok(new { status = "ok" }))
    .AllowAnonymous();

app.Run();
