using System.Text.RegularExpressions;

namespace Retail.Api;

internal static class RegisterCode
{
    public static string? Normalize(string? value)
    {
        if (value is null) return null;
        var code = value.Trim().ToUpperInvariant();
        if (!Regex.IsMatch(code, @"\A[A-Z0-9][A-Z0-9_-]{0,31}\z", RegexOptions.CultureInvariant))
            throw RetailException.Invalid("Register code must contain 1–32 letters, digits, hyphens or underscores.");
        return code;
    }
}
