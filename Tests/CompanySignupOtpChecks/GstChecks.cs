using System.Net;
using System.Text;
using System.Text.Json;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

static class GstChecks
{
    public static async Task Run(IConfiguration configuration,IDataProtectionProvider protection,Action<bool,string> check)
    {
        var store=new ErpNextGstSettingsStore(configuration,protection);
        var model=store.Settings();model.Url="https://erp.example.test";model.ApiKey="fixture-key";model.ApiSecret="fixture-secret";
        store.Save(model,"fixture@example.test","Configure GST integration");
        var saved=store.Settings();
        check(saved.HasApiKey&&saved.HasApiSecret&&saved.ApiKey is null&&saved.ApiSecret is null,"ERPNext configuration never returns saved API credentials");
        using(var c=new SqlConnection(configuration.GetConnectionString("DefaultConnection")))
        {
            c.Open();using var cmd=new SqlCommand("SELECT ApiKeyProtected,ApiSecretProtected FROM PlatformErpNextSettings WHERE Id=1",c);
            using var r=cmd.ExecuteReader();r.Read();check(!r.GetString(0).Contains("fixture-key")&&!r.GetString(1).Contains("fixture-secret"),"ERPNext API key and secret are encrypted in the database");
        }
        store.Save(saved,"fixture@example.test","Keep saved API credentials");
        var credentials=store.GetCredentials();check(credentials.Key=="fixture-key"&&credentials.Secret=="fixture-secret","blank API fields retain the existing credentials");
        saved=store.Settings();saved.Url="https://other.example.test";
        try { store.Save(saved,"fixture@example.test","Switch site");throw new Exception("Credentials were forwarded to a new site"); }
        catch(InvalidOperationException){check(true,"changing ERPNext site requires re-entering credentials");}
        const string gstin="27ABCDE1234F1Z5";
        var handler=new FakeGstHandler();using var client=new HttpClient(handler);using var cache=new MemoryCache(new MemoryCacheOptions());
        var service=new ErpNextGstLookup(client,store,cache,NullLogger<ErpNextGstLookup>.Instance);
        var details=await service.FetchAsync(gstin.ToLowerInvariant());
        check(details.CompanyName=="Example & Company"&&details.CompanyAddress.Contains("Mumbai")&&details.PanNumber=="ABCDE1234F"&&details.CompanyType is null,"GST lookup maps ERPNext company name, address and PAN without inventing a company type");
        check(handler.Authorization=="token fixture-key:fixture-secret"&&handler.RequestUri!.Query.Contains("gstin="+gstin),"GST lookup uses server-side token authentication and normalized GSTIN");
        await service.FetchAsync(gstin);check(handler.Calls==1,"repeated GST lookup uses a short-lived success cache");
        using var wrong=JsonDocument.Parse("{\"message\":{\"gstin\":\"29ABCDE1234F1Z5\",\"business_name\":\"Wrong company\"}}");
        try{ErpNextGstLookup.Parse(wrong.RootElement,gstin);throw new Exception("Mismatched GST response accepted");}
        catch(GstLookupException){check(true,"mismatched upstream GST number is rejected");}
        try{await service.FetchAsync("invalid");throw new Exception("Invalid GST accepted");}
        catch(GstLookupException){check(handler.Calls==1,"invalid GST numbers never call ERPNext");}
    }
    private sealed class FakeGstHandler:HttpMessageHandler
    {
        public int Calls{get;private set;}public string? Authorization{get;private set;}public Uri? RequestUri{get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            Calls++;Authorization=request.Headers.Authorization?.ToString();RequestUri=request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("""
                {"message":{"gstin":"27ABCDE1234F1Z5","business_name":"Example &amp; Company","status":"Active","permanent_address":{"address_line1":"10 Business Road","address_line2":"Fort","city":"Mumbai","state":"Maharashtra","pincode":"400001","country":"India"}}}
                """,Encoding.UTF8,"application/json")});
        }
    }
}
