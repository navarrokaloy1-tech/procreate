using ProCreateApi.Data;
using ProCreateApi.Models;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace ProCreateApi.Services.Auth;

/// <summary>
/// Mints the application's own session token. Every sign-in route — staff
/// password, patient password, single sign-on — ends here, so a session looks
/// the same to the rest of the API however it was started.
/// </summary>
public class TokenIssuer
{
    /// <summary>
    /// The role carried by a patient token. Not one of the staff roles, so a
    /// patient can never satisfy a staff-only policy by accident.
    /// </summary>
    public const string PatientRole = "Patient";

    /// <summary>
    /// Carried only while the account is still on a temporary password. See
    /// <see cref="TemporaryPasswordGate"/>, which turns such a session away
    /// from everything but changing it.
    /// </summary>
    public const string MustChangePasswordClaim = "mustChangePassword";

    private readonly AppDbContext _db;
    private readonly IConfiguration _config;

    public TokenIssuer(AppDbContext db, IConfiguration config)
    {
        _db = db;
        _config = config;
    }

    /// <summary>Starts a staff session and stamps the login time.</summary>
    public async Task<object> CreateStaffSessionAsync(User user)
    {
        // Drives the online/offline dot on the account list.
        user.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        // A custom role narrows the sidebar to its feature set; null leaves the
        // built-in role to decide what the account sees. LabCategories narrows
        // the Laboratory console further — empty means every department.
        List<string>? features = null;
        List<string>? labCategories = null;
        if (user.CustomRoleId is int roleId)
        {
            var role = await _db.CustomRoles.FindAsync(roleId);
            features = role?.FeatureList();
            labCategories = role?.LabCategoryList();
        }

        // Normalised on the way out, so an account still stored under the
        // retired super administrator key signs in as the clinic
        // administrator it was folded into rather than as a role no
        // [Authorize] attribute names any more.
        var roleKey = Roles.Normalise(user.Role);

        var token = IssueToken(
            subject: user.Id,
            name: user.Username,
            role: roleKey,
            fullName: user.FullName,
            mustChangePassword: user.MustChangePassword);

        return new
        {
            token,
            user = new { user.Id, user.Username, user.FullName, Role = roleKey, user.Email, user.MustChangePassword, features, labCategories }
        };
    }

    /// <summary>Starts a patient portal session and stamps the login time.</summary>
    public async Task<object> CreatePatientSessionAsync(Patient patient)
    {
        patient.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var fullName = string.Join(' ', new[] { patient.FirstName, patient.LastName }
            .Where(part => !string.IsNullOrWhiteSpace(part)));

        var token = IssueToken(
            subject: patient.Id,
            name: patient.PatientCode,
            role: PatientRole,
            fullName: fullName);

        return new
        {
            token,
            user = new
            {
                patient.Id,
                username = patient.PatientCode,
                fullName,
                role = PatientRole,
                patient.Email,
                patient.PatientCode
            }
        };
    }

    /// <summary>
    /// A fresh token for a session that is carrying on, rather than one just
    /// started.
    ///
    /// Changing a password is the case: the token in hand says the temporary
    /// password still stands and the gate believes it, so without this the
    /// account would have to sign in again immediately after doing the one
    /// thing it was being held to do. Deliberately does not stamp the login
    /// time - they did not just log in.
    /// </summary>
    public string RefreshStaffToken(User user) =>
        IssueToken(
            subject: user.Id,
            name: user.Username,
            role: Roles.Normalise(user.Role),
            fullName: user.FullName,
            mustChangePassword: user.MustChangePassword);

    private string IssueToken(int subject, string name, string role, string fullName,
        bool mustChangePassword = false)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_config["Jwt:Key"]!));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, subject.ToString()),
            new(ClaimTypes.Name, name),
            new(ClaimTypes.Role, role),
            new("fullName", fullName)
        };

        // Written only when it is true, so an ordinary session carries
        // nothing extra and the gate reads a missing claim as "nothing to do".
        if (mustChangePassword)
            claims.Add(new Claim(MustChangePasswordClaim, "true"));

        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"],
            audience: _config["Jwt:Audience"],
            claims: claims,
            expires: DateTime.UtcNow.AddHours(8),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
