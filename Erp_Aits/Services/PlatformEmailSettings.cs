using System.Data;
using System.Net;
using System.Net.Mail;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public interface IPlatformEmailSettings
{
    SmtpSettings Get();
}

// Ordinary class: its default ToString() cannot inadvertently print the password.
public sealed class SmtpSettings(string user, string password, string host, int port, bool enableSsl)
{
    public string User { get; } = user;
    public string Password { get; } = password;
    public string Host { get; } = host;
    public int Port { get; } = port;
    public bool EnableSsl { get; } = enableSsl;
}

public sealed class PlatformEmailSettings(IConfiguration configuration, IDataProtectionProvider protection) : IPlatformEmailSettings
{
    public static IDataProtector Protector(IDataProtectionProvider provider) =>
        provider.CreateProtector("CRM.PlatformSmtpCredentials.v1");

    public static void EnsureSchema(string connectionString)
    {
        using var connection = new SqlConnection(connectionString); connection.Open();
        using var stream = typeof(PlatformEmailSettings).Assembly.GetManifestResourceStream("Erp_Aits.Database.PlatformEmailSettings.sql")!;
        using var reader = new StreamReader(stream);
        using var command = new SqlCommand(reader.ReadToEnd(), connection);
        command.ExecuteNonQuery();
    }

    public SmtpSettings Get()
    {
        using var connection = new SqlConnection(configuration.GetConnectionString("DefaultConnection")); connection.Open();
        using var command = new SqlCommand("SELECT SenderEmail,SmtpPasswordProtected,SmtpHost,SmtpPort,SmtpEnableSsl FROM dbo.PlatformSettings WHERE Id=1", connection);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || string.IsNullOrWhiteSpace(reader.GetString(0)) || string.IsNullOrEmpty(reader.GetString(1)))
            throw new InvalidOperationException("Configure the sender email and app password in Super Admin > Configuration.");
        return new(reader.GetString(0), Protector(protection).Unprotect(reader.GetString(1)), reader.GetString(2), reader.GetInt32(3), reader.GetBoolean(4));
    }

    public bool ImportLegacy()
    {
        using var connection = new SqlConnection(configuration.GetConnectionString("DefaultConnection")); connection.Open();
        using var transaction = connection.BeginTransaction(IsolationLevel.Serializable);
        using var check = new SqlCommand("SELECT EmailConfigured FROM dbo.PlatformSettings WITH (UPDLOCK,HOLDLOCK) WHERE Id=1", connection, transaction);
        if (check.ExecuteScalar() is true) return false;
        var sender = configuration["EmailSettings:User"]?.Trim();
        var password = configuration["EmailSettings:Password"];
        if (string.IsNullOrWhiteSpace(sender) || string.IsNullOrEmpty(password)) return false;
        using var save = new SqlCommand("""
            UPDATE dbo.PlatformSettings SET SenderEmail=@Sender,SmtpPasswordProtected=@Password,
                SmtpHost=@Host,SmtpPort=@Port,SmtpEnableSsl=@Ssl,EmailConfigured=1,Revision=Revision+1 WHERE Id=1;
            INSERT dbo.PlatformAudit(Actor,Action,BeforeValue,AfterValue,Reason)
            VALUES(N'System',N'Platform email settings imported',N'',@Sender,N'Migrated existing email configuration to protected database storage');
            """, connection, transaction);
        save.Parameters.AddWithValue("@Sender", sender);
        save.Parameters.AddWithValue("@Password", Protector(protection).Protect(password));
        save.Parameters.AddWithValue("@Host", configuration["EmailSettings:Host"] ?? "smtp.gmail.com");
        save.Parameters.AddWithValue("@Port", configuration.GetValue("EmailSettings:Port", 587));
        save.Parameters.AddWithValue("@Ssl", configuration.GetValue("EmailSettings:EnableSsl", true));
        save.ExecuteNonQuery(); transaction.Commit(); return true;
    }

    public static SmtpClient CreateClient(SmtpSettings settings) => new(settings.Host, settings.Port)
    {
        EnableSsl = settings.EnableSsl,
        UseDefaultCredentials = false,
        Credentials = new NetworkCredential(settings.User, settings.Password),
        Timeout = 20000
    };
}
