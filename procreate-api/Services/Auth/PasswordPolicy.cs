using System.Text;

namespace ProCreateApi.Services.Auth;

/// <summary>
/// What the clinic accepts as a password, in one place.
///
/// Patient sign-up, the forced change after a temporary password and an
/// ordinary change all answer from here, so a password refused on one screen
/// is refused on the others, for the same stated reason.
/// </summary>
public static class PasswordPolicy
{
    /// <summary>The length the patient sign-up form has always asked for.</summary>
    public const int MinimumLength = 8;

    /// <summary>
    /// BCrypt hashes the first 72 bytes and ignores the rest without a word,
    /// so a longer password would be accepted and then only partly checked:
    /// two passphrases sharing a long opening would both open the account.
    /// Refusing one outright is honest; quietly truncating it is not.
    /// </summary>
    public const int MaximumBytes = 72;

    /// <summary>The complaint to show, or null when the password will do.</summary>
    public static string? Validate(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
            return "Enter a new password.";

        if (password.Length < MinimumLength)
            return $"Choose a password of at least {MinimumLength} characters.";

        // Measured in bytes, which is what BCrypt counts; for anything typed
        // on a keyboard that is the character count.
        if (Encoding.UTF8.GetByteCount(password) > MaximumBytes)
            return $"That password is too long. Keep it to {MaximumBytes} characters or fewer.";

        return null;
    }
}
