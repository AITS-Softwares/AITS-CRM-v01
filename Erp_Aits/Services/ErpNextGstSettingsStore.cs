using System.Data;
using System.Text.RegularExpressions;
using Erp_Aits.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Services;

public sealed class ErpNextCredentials(string url,string method,string key,string secret)
{
    public string Url { get; }=url;
    public string Method { get; }=method;
    public string Key { get; }=key;
    public string Secret { get; }=secret;
}

public sealed class ErpNextGstSettingsStore(IConfiguration configuration,IDataProtectionProvider protection)
{
    private IDataProtector KeyProtector=>protection.CreateProtector("CRM.ErpNext.ApiKey.v1");
    private IDataProtector SecretProtector=>protection.CreateProtector("CRM.ErpNext.ApiSecret.v1");
    private SqlConnection Open(){var c=new SqlConnection(configuration.GetConnectionString("DefaultConnection"));c.Open();return c;}
    public static void EnsureSchema(string connectionString)
    {
        using var c=new SqlConnection(connectionString);c.Open();
        using var stream=typeof(ErpNextGstSettingsStore).Assembly.GetManifestResourceStream("Erp_Aits.Database.ErpNextGstSettings.sql")!;
        using var reader=new StreamReader(stream);using var cmd=new SqlCommand(reader.ReadToEnd(),c);cmd.ExecuteNonQuery();
    }
    public ErpNextGstSettingsModel Settings()
    {
        using var c=Open();using var cmd=new SqlCommand("SELECT Url,GstMethod,ApiKeyProtected,ApiSecretProtected,Revision FROM dbo.PlatformErpNextSettings WHERE Id=1",c);
        using var r=cmd.ExecuteReader();r.Read();
        return new(){Url=r.GetString(0),GstMethod=r.GetString(1),HasApiKey=r.GetString(2).Length>0,HasApiSecret=r.GetString(3).Length>0,Revision=r.GetInt32(4)};
    }
    public ErpNextCredentials GetCredentials()
    {
        using var c=Open();using var cmd=new SqlCommand("SELECT Url,GstMethod,ApiKeyProtected,ApiSecretProtected FROM dbo.PlatformErpNextSettings WHERE Id=1",c);
        using var r=cmd.ExecuteReader();
        if(!r.Read()||string.IsNullOrWhiteSpace(r.GetString(0))||r.GetString(2).Length==0||r.GetString(3).Length==0)
            throw new InvalidOperationException("Configure ERPNext GST lookup in Super Admin > Configuration.");
        return new(r.GetString(0),r.GetString(1),KeyProtector.Unprotect(r.GetString(2)),SecretProtector.Unprotect(r.GetString(3)));
    }
    public void Save(ErpNextGstSettingsModel model,string actor,string reason)
    {
        if(string.IsNullOrWhiteSpace(reason)||reason.Length>500)throw new InvalidOperationException("Supply a reason of up to 500 characters.");
        var url=model.Url?.Trim().TrimEnd('/')??"";
        if(url.Length>500||(url.Length>0&&(!Uri.TryCreate(url,UriKind.Absolute,out var parsed)||parsed.Scheme!="https"||parsed.UserInfo.Length>0||parsed.Query.Length>0||parsed.Fragment.Length>0)))
            throw new InvalidOperationException("Enter a valid HTTPS ERPNext site URL without credentials or a query string.");
        var method=model.GstMethod?.Trim()??"";
        if(method.Length>255||!Regex.IsMatch(method,@"^/api/method/[A-Za-z0-9_.]+$"))throw new InvalidOperationException("Enter a valid /api/method/ GST method path.");
        var key=model.ApiKey?.Trim()??"";var secret=model.ApiSecret?.Trim()??"";
        if(key.Length>512||secret.Length>512||key.Any(char.IsWhiteSpace)||secret.Any(char.IsWhiteSpace)||key.Contains(':')||secret.Contains(':'))throw new InvalidOperationException("Enter valid ERPNext API credentials without spaces or colons.");
        if(model.ClearCredentials&&(key.Length>0||secret.Length>0))throw new InvalidOperationException("Enter new credentials or choose to remove them.");
        using var c=Open();using var tx=c.BeginTransaction(IsolationLevel.Serializable);
        using var find=new SqlCommand("SELECT Url,ApiKeyProtected,ApiSecretProtected FROM dbo.PlatformErpNextSettings WITH(UPDLOCK) WHERE Id=1",c,tx);
        string oldUrl,oldKey,oldSecret;
        using(var r=find.ExecuteReader()){r.Read();oldUrl=r.GetString(0);oldKey=r.GetString(1);oldSecret=r.GetString(2);}
        if(url.Length>0&&oldUrl.Length>0&&!url.Equals(oldUrl,StringComparison.OrdinalIgnoreCase)&&(oldKey.Length>0||oldSecret.Length>0)&&!model.ClearCredentials&&(key.Length==0||secret.Length==0))
            throw new InvalidOperationException("Enter both API credentials when changing the ERPNext site.");
        var savedKey=model.ClearCredentials?"":key.Length>0?KeyProtector.Protect(key):oldKey;
        var savedSecret=model.ClearCredentials?"":secret.Length>0?SecretProtector.Protect(secret):oldSecret;
        if(!model.ClearCredentials&&((savedKey.Length>0)!=(savedSecret.Length>0)))throw new InvalidOperationException("Both API key and API secret are required.");
        if((savedKey.Length>0||savedSecret.Length>0)&&url.Length==0)throw new InvalidOperationException("Enter the ERPNext site URL for these credentials.");
        using var save=new SqlCommand("""
            UPDATE dbo.PlatformErpNextSettings SET Url=@Url,GstMethod=@Method,ApiKeyProtected=@Key,ApiSecretProtected=@Secret,Revision=Revision+1,UpdatedAtUtc=SYSUTCDATETIME()
            WHERE Id=1 AND Revision=@Revision;
            """,c,tx);
        save.Parameters.AddWithValue("@Url",url);save.Parameters.AddWithValue("@Method",method);save.Parameters.AddWithValue("@Key",savedKey);save.Parameters.AddWithValue("@Secret",savedSecret);save.Parameters.AddWithValue("@Revision",model.Revision);
        if(save.ExecuteNonQuery()!=1)throw new InvalidOperationException("ERPNext settings changed in another session. Reload before saving.");
        using var audit=new SqlCommand("INSERT dbo.PlatformAudit(Actor,Action,BeforeValue,AfterValue,Reason) VALUES(@Actor,N'ERPNext GST settings changed',@Before,@After,@Reason)",c,tx);
        audit.Parameters.AddWithValue("@Actor",actor);audit.Parameters.AddWithValue("@Before",oldUrl);
        audit.Parameters.AddWithValue("@After",$"Site: {url}; method: {method}; credentials: {(model.ClearCredentials?"removed":key.Length>0||secret.Length>0?"changed":"retained")}");
        audit.Parameters.AddWithValue("@Reason",reason.Trim());audit.ExecuteNonQuery();tx.Commit();
    }
}
