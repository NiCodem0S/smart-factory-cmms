namespace SmartFactoryCMMS.Api.Security;

public static class PasswordPolicy
{
    public const int MinLength = 8;
    public const int MaxLength = 128;

    private static readonly HashSet<string> CommonWeakPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "password",
        "password1",
        "password123",
        "12345678",
        "123456789",
        "1234567890",
        "qwerty123",
        "admin123",
        "admin1234",
        "letmein123",
        "welcome123",
        "smartfactory",
        "changeme123",
        "aaaaaaaa",
        "00000000"
    };

    public static (bool IsValid, string? ErrorMessage) Validate(string? password)
    {
        if (string.IsNullOrWhiteSpace(password))
        {
            return (false, "Password is required.");
        }

        if (password.Length < MinLength || password.Length > MaxLength)
        {
            return (false, $"Password must be between {MinLength} and {MaxLength} characters.");
        }

        if (CommonWeakPasswords.Contains(password.Trim()))
        {
            return (false, "Password is too common. Choose a stronger password.");
        }

        var hasUpper = password.Any(char.IsUpper);
        var hasLower = password.Any(char.IsLower);
        var hasDigit = password.Any(char.IsDigit);
        var hasSymbol = password.Any(ch => !char.IsLetterOrDigit(ch));

        var classes = (hasUpper ? 1 : 0) + (hasLower ? 1 : 0) + (hasDigit ? 1 : 0) + (hasSymbol ? 1 : 0);
        if (classes < 3)
        {
            return (false, "Password must include at least three of: uppercase letter, lowercase letter, number, and special symbol.");
        }

        return (true, null);
    }
}
