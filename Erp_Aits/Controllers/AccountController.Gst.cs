using System.Security.Cryptography;
using System.Text.Json;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.Mvc;

namespace Erp_Aits.Controllers;

public partial class AccountController
{
    [HttpPost,ValidateAntiForgeryToken]
    public async Task<IActionResult> FetchGstDetails(GstLookupInput input)
    {
        if(!TrialSignupEnabled())return NotFound();
        var gstin=input.Gstin?.Trim().ToUpperInvariant()??"";
        if(!ModelState.IsValid||!ErpNextGstLookup.ValidGstin(gstin))return Json(new {success=false,message="Enter a valid 15-character GST number."});
        try
        {
            var service=HttpContext.RequestServices.GetRequiredService<ErpNextGstLookup>();
            var details=await service.FetchAsync(gstin,HttpContext.RequestAborted);
            return Json(new {success=true,data=details,message="Company details fetched. Review them before continuing."});
        }
        catch(GstLookupException ex){return Json(new {success=false,message=ex.Message});}
        catch(OperationCanceledException) when(!HttpContext.RequestAborted.IsCancellationRequested){return Json(new {success=false,message="GST lookup timed out. Please try again or enter the details manually."});}
        catch(Exception ex) when(ex is HttpRequestException or JsonException or InvalidOperationException or CryptographicException)
        {
            _logger.LogWarning("GST lookup unavailable ({ErrorType})",ex.GetType().Name);
            return Json(new {success=false,message="GST lookup is currently unavailable. You can enter company details manually."});
        }
    }
}
