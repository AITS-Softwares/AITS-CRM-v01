using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public static class CompanySignupOtp
{
    public const int LifetimeMinutes = 10;
    public const int ResendSeconds = 60;
    public const int MaxAttempts = 5;
    public const int VerificationMinutes = 30;

    public static string Generate() => RandomNumberGenerator.GetInt32(1_000_000)
        .ToString("D6", CultureInfo.InvariantCulture);

    public static IDataProtector Protector(IDataProtectionProvider provider) =>
        provider.CreateProtector("ConversIQ.CompanySignup.Otp.v1");

    public static string ProtectHash(IDataProtector protector, Guid id, string code) =>
        protector.Protect(Convert.ToHexString(Hash(id, code)));

    public static bool Matches(IDataProtector protector, Guid id, string? code, string protectedHash)
    {
        if (code is null || code.Length != 6 || code.Any(c => c < '0' || c > '9')) return false;
        return CryptographicOperations.FixedTimeEquals(
            Convert.FromHexString(protector.Unprotect(protectedHash)), Hash(id, code));
    }

    private static byte[] Hash(Guid id, string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{id:N}:{code}"));

    public static void EnsureSchema(SqlConnection connection)
    {
        using var stream = typeof(CompanySignupOtp).Assembly.GetManifestResourceStream(
            "Erp_Aits.Database.CompanySignupVerification.sql")!;
        using var reader = new StreamReader(stream);
        using var command = new SqlCommand(reader.ReadToEnd(), connection);
        command.ExecuteNonQuery();
    }
}
