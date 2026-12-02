using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Erp_Aits.Models;
using Microsoft.Extensions.Caching.Memory;

namespace Erp_Aits.Services;

public sealed class GstLookupException(string message):Exception(message);

public sealed class ErpNextGstLookup(HttpClient client,ErpNextGstSettingsStore settings,IMemoryCache cache,ILogger<ErpNextGstLookup> logger)
{
    public static bool ValidGstin(string? gstin)=>gstin is not null&&Regex.IsMatch(gstin,@"^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$");

    public async Task<GstCompanyDetails> FetchAsync(string gstin,CancellationToken cancellationToken=default)
    {
        gstin=gstin.Trim().ToUpperInvariant();
        if(!ValidGstin(gstin))throw new GstLookupException("Enter a valid 15-character GST number.");
        var credentials=settings.GetCredentials();
        var cacheKey=$"GST:{credentials.Url}:{credentials.Method}:{gstin}";
        if(cache.TryGetValue<GstCompanyDetails>(cacheKey,out var cached)&&cached is not null)return cached;
        var uri=new Uri(new Uri(credentials.Url.TrimEnd('/')+"/"),credentials.Method.TrimStart('/')+"?gstin="+Uri.EscapeDataString(gstin));
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        request.Headers.Authorization=new AuthenticationHeaderValue("token",$"{credentials.Key}:{credentials.Secret}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response=await client.SendAsync(request,cancellationToken);
        if(!response.IsSuccessStatusCode)
        {
            logger.LogWarning("ERPNext GST lookup returned HTTP {StatusCode}",(int)response.StatusCode);
            throw new GstLookupException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                ? "GST lookup is currently unavailable. Please enter the details manually or contact support."
                : "GST details could not be fetched. Check the GST number or enter the details manually.");
        }
        using var stream=await response.Content.ReadAsStreamAsync(cancellationToken);
        using var json=await JsonDocument.ParseAsync(stream,cancellationToken:cancellationToken);
        var details=Parse(json.RootElement,gstin);
        cache.Set(cacheKey,details,TimeSpan.FromMinutes(10));
        return details;
    }

    public static GstCompanyDetails Parse(JsonElement root,string gstin)
    {
        var data=root.TryGetProperty("message",out var message)?message:root;
        if(data.ValueKind!=JsonValueKind.Object)throw new GstLookupException("No GST details were returned. You can enter company details manually.");
        static string Text(JsonElement element,params string[] keys)
        {
            foreach(var key in keys)
                if(element.ValueKind==JsonValueKind.Object&&element.TryGetProperty(key,out var value))
                {
                    var text=value.ValueKind==JsonValueKind.String?value.GetString():value.ValueKind==JsonValueKind.Number?value.GetRawText():null;
                    if(!string.IsNullOrWhiteSpace(text))return WebUtility.HtmlDecode(text.Trim());
                }
            return "";
        }
        var returnedGstin=Text(data,"gstin").ToUpperInvariant();
        if(returnedGstin.Length>0&&!returnedGstin.Equals(gstin,StringComparison.OrdinalIgnoreCase))throw new GstLookupException("The GST service returned a different GST number. Please check your entry.");
        var name=Text(data,"business_name","legal_name","trade_name","lgnm","tradeNam");
        if(name.Length==0)throw new GstLookupException("No company details were found for this GST number.");
        var address=default(JsonElement);
        if(data.TryGetProperty("permanent_address",out var permanent)&&permanent.ValueKind==JsonValueKind.Object)address=permanent;
        else if(data.TryGetProperty("all_addresses",out var all)&&all.ValueKind==JsonValueKind.Array&&all.GetArrayLength()>0)address=all[0];
        var parts=new[]{Text(address,"address_line1"),Text(address,"address_line2"),Text(address,"city"),Text(address,"state"),Text(address,"pincode"),Text(address,"country")};
        if(parts.All(string.IsNullOrWhiteSpace)&&data.TryGetProperty("pradr",out var raw)&&raw.ValueKind==JsonValueKind.Object&&raw.TryGetProperty("addr",out var addr))
            parts=new[]{Text(addr,"bno"),Text(addr,"flno"),Text(addr,"bnm"),Text(addr,"st"),Text(addr,"loc"),Text(addr,"city","dst"),Text(addr,"stcd"),Text(addr,"pncd"),"India"};
        var companyAddress=string.Join(", ",parts.Where(p=>!string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase));
        var type=Text(data,"constitution_of_business","ctb","company_type").ToUpperInvariant() switch
        {
            "PRIVATE LIMITED COMPANY" or "PRIVATE LIMITED"=>"Private Limited",
            "PUBLIC LIMITED COMPANY" or "PUBLIC LIMITED"=>"Public Limited",
            "LIMITED LIABILITY PARTNERSHIP" or "LLP"=>"LLP",
            "PROPRIETORSHIP" or "SOLE PROPRIETORSHIP"=>"Sole Proprietorship",
            "PARTNERSHIP"=>"Partnership",
            "ONE PERSON COMPANY"=>"One Person Company",
            _=>null
        };
        return new(gstin,name,companyAddress,gstin.Substring(2,10),type,Text(data,"status","sts"));
    }
}
