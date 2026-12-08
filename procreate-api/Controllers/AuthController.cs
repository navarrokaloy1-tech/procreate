using ProCreateApi.Data;
using ProCreateApi.Models;
using ProCreateApi.Services.Audit;
using ProCreateApi.Services.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ProCreateApi.Controllers;

/// <summary>
/// Password sign-in, for staff and for patients. Single sign-on lives in
/// <see cref="AuthSsoController"/>; both end at the same
/// <see cref="TokenIssuer"/>, so the session that comes out is identical.
/// </summary>
[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly TokenIssuer _tokens;
    private readonly LoginAudit _audit;
    private readonly AuditTrail _trail;

    public AuthController(AppDbContext db, TokenIssuer tokens, LoginAudit audit, AuditTrail trail)
    {
        _db = db;
        _tokens = tokens;
        _audit = audit;
        _trail = trail;
    }

    // ----------------------------------------------------------
    // Staff
    // ----------------------------------------------------------

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest req)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Username == req.Username && u.IsActive);
        if (user is null || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
        {
            await _audit.RecordFailureAsync(HttpContext, "Password", "Staff",
                req.Username, "Invalid username or password");
            return Unauthorized(new { message = "Invalid username or password" });
        }

        var session = await _tokens.CreateStaffSessionAsync(user);
        await _audit.RecordSuccessAsync(HttpContext, "Password", "Staff",
            req.Username, user.Id, user.FullName, user.Role);
        return Ok(session);
    }

    // ----------------------------------------------------------
    // Patients
    // ----------------------------------------------------------

    /// <summary>
    /// Portal sign-in. The patient identifies themselves by the email or
    /// mobile number on their record, whichever they registered with.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("patient-login")]
    public async Task<IActionResult> PatientLogin([FromBody] LoginRequest req)
    {
        var identifier = (req.Username ?? string.Empty).Trim();
        if (identifier.Length == 0 || string.IsNullOrEmpty(req.Password))
        {
            await _audit.RecordFailureAsync(HttpContext, "Password", "Patient",
                identifier, "Missing sign-in details");
            return Unauthorized(new { message = "Invalid sign-in details" });
        }

        var patient = await _db.Patients.FirstOrDefaultAsync(p =>
            p.PortalEnabled &&
            (p.Email == identifier || p.ContactNumber == identifier || p.PatientCode == identifier));

        // Same reply whichever half is wrong, so this cannot be used to work
        // out which numbers and addresses are registered.
        if (patient is null ||
            patient.PasswordHash.Length == 0 ||
            !BCrypt.Net.BCrypt.Verify(req.Password, patient.PasswordHash))
        {
            await _audit.RecordFailureAsync(HttpContext, "Password", "Patient",
                identifier, "Invalid sign-in details");
            return Unauthorized(new { message = "Invalid sign-in details" });
        }

        var session = await _tokens.CreatePatientSessionAsync(patient);
        var patientName = string.Join(' ', new[] { patient.FirstName, patient.LastName }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        await _audit.RecordSuccessAsync(HttpContext, "Password", "Patient",
            identifier, patient.Id, patientName, TokenIssuer.PatientRole);
        return Ok(session);
    }

    // ----------------------------------------------------------
    // Changing your own password
    // ----------------------------------------------------------

    /// <summary>
    /// Changes the signed-in staff account's own password, and clears the
    /// temporary-password flag with it.
    ///
    /// Whose password it is comes from the token and nowhere else, so there
    /// is no account id for a caller to tamper with: this can only ever
    /// change the password of whoever holds the session. The current
    /// password is checked again even though they are already signed in, so
    /// someone who walks up to an unattended screen cannot lock the owner out
    /// of their own account.
    /// </summary>
    [Authorize]
    [AllowWhilePasswordTemporary]
    [HttpPost("change-password")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest req)
    {
        // A patient token carries a Patient id, and patient 7 is not staff
        // member 7. Letting one through here would change a stranger's
        // password; patients have their own route below.
        if (User.Is(TokenIssuer.PatientRole)) return Forbid();

        if (User.Id() is not int userId) return Unauthorized();

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId && u.IsActive);
        if (user is null) return Unauthorized();

        var failure = CheckChange(req, user.PasswordHash);
        if (failure is not null) return BadRequest(new { message = failure });

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);

        // They have chosen their own now, so the badge on the account list
        // and the prompt that follows them around both come off.
        user.MustChangePassword = false;

        _trail.Record(User, AuditEntities.UserAccount, user.Id,
            AuditActions.Updated, "Changed their own password.");
        await _db.SaveChangesAsync();

        // The token in hand still says the temporary password stands, and
        // the gate takes it at its word. Hand back one that does not, so the
        // session carries straight on into the console instead of being
        // turned away from the thing it has just earned.
        return Ok(new
        {
            message = "Your password has been changed.",
            mustChangePassword = false,
            token = _tokens.RefreshStaffToken(user)
        });
    }

    /// <summary>
    /// Changes the signed-in patient's own portal password. The same rules as
    /// the staff route, applied to the patient record instead.
    /// </summary>
    [Authorize(Roles = TokenIssuer.PatientRole)]
    [HttpPost("patient-change-password")]
    public async Task<IActionResult> PatientChangePassword([FromBody] ChangePasswordRequest req)
    {
        if (User.Id() is not int patientId) return Unauthorized();

        var patient = await _db.Patients.FirstOrDefaultAsync(p =>
            p.Id == patientId && p.PortalEnabled);
        if (patient is null) return Unauthorized();

        var failure = CheckChange(req, patient.PasswordHash);
        if (failure is not null) return BadRequest(new { message = failure });

        patient.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);

        _trail.Record(User, AuditEntities.Patient, patient.Id,
            AuditActions.Updated, "Changed their own portal password.", patient.Id);
        await _db.SaveChangesAsync();

        return Ok(new { message = "Your password has been changed." });
    }

    /// <summary>
    /// The part of a password change that reads the same for staff and for
    /// patients: the current password has to match, the new one has to meet
    /// the policy, the confirmation has to agree with it, and it has to be
    /// genuinely new - otherwise "choose your own password" could be answered
    /// by retyping the temporary one.
    /// </summary>
    private static string? CheckChange(ChangePasswordRequest req, string currentHash)
    {
        if (!Matches(req.CurrentPassword, currentHash))
            return "That is not your current password.";

        var policy = PasswordPolicy.Validate(req.NewPassword);
        if (policy is not null) return policy;

        if (req.NewPassword != req.ConfirmPassword)
            return "The two new passwords do not match.";

        if (Matches(req.NewPassword, currentHash))
            return "Choose a password you are not already using.";

        return null;
    }

    /// <summary>
    /// BCrypt throws rather than returning false when the stored hash is
    /// empty or malformed - which is what a patient record carries before a
    /// password has ever been set. A hash nobody can satisfy is a "no", not
    /// a 500.
    /// </summary>
    private static bool Matches(string? password, string hash)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(hash)) return false;
        try { return BCrypt.Net.BCrypt.Verify(password, hash); }
        catch { return false; }
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    public IActionResult Logout() => Ok(new { message = "Logged out" });
}

public record LoginRequest(string Username, string Password);

/// <summary>
/// A password change. There is no account id in it: the account is whoever
/// holds the session, read from the token.
/// </summary>
public record ChangePasswordRequest(
    string? CurrentPassword,
    string? NewPassword,
    string? ConfirmPassword);
