using System.ComponentModel.DataAnnotations;

namespace Erp_Aits.Models;

public sealed class ErpNextGstSettingsModel
{
    [StringLength(500)] public string? Url { get; set; }
    [Required, StringLength(255)] public string GstMethod { get; set; } = "/api/method/india_compliance.gst_india.utils.gstin_info.get_gstin_info";
    [StringLength(512), DataType(DataType.Password)] public string? ApiKey { get; set; }
    [StringLength(512), DataType(DataType.Password)] public string? ApiSecret { get; set; }
    public bool HasApiKey { get; set; }
    public bool HasApiSecret { get; set; }
    public bool ClearCredentials { get; set; }
    public int Revision { get; set; }
}

public sealed class GstLookupInput
{
    [Required, RegularExpression(@"^[0-9]{2}[A-Za-z]{5}[0-9]{4}[A-Za-z][1-9A-Za-z][Zz][0-9A-Za-z]$")]
    public string Gstin { get; set; } = "";
}

public sealed record GstCompanyDetails(string Gstin, string CompanyName, string CompanyAddress, string PanNumber, string? CompanyType, string? Status);
