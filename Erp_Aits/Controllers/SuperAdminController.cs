using System.Security.Claims;
using Erp_Aits.Models;
using Erp_Aits.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;

namespace Erp_Aits.Controllers;

[Authorize(AuthenticationSchemes=PlatformAdminStore.Scheme, Roles=PlatformAdminStore.Role)]
[EnableRateLimiting("account")]
public sealed class SuperAdminController(PlatformAdminStore store, ILogger<SuperAdminController> logger) : Controller
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        if (User.IsInRole(PlatformAdminStore.Role)) ViewBag.NewRequests = store.NewRequestCount();
        base.OnActionExecuting(context);
    }

    [AllowAnonymous, HttpGet]
    public IActionResult Login() => User.IsInRole(PlatformAdminStore.Role) ? RedirectToAction(nameof(Index)) : View(new PlatformLogin());

    [AllowAnonymous, HttpPost, ValidateAntiForgeryToken, DisableRateLimiting]
    public async Task<IActionResult> Login(PlatformLogin model)
    {
        var admin = ModelState.IsValid ? store.Authenticate(model.Email, model.Password) : null;
        if (admin is null)
        {
            ModelState.Clear();
            ModelState.AddModelError("", "Invalid credentials.");
            return View(model);
        }
        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, admin.Id.ToString()), new Claim(ClaimTypes.Name, admin.Email),
            new Claim(ClaimTypes.Role, PlatformAdminStore.Role), new Claim("stamp", admin.Stamp.ToString())
        }, PlatformAdminStore.Scheme);
        await HttpContext.SignInAsync(PlatformAdminStore.Scheme, new ClaimsPrincipal(identity),
            new AuthenticationProperties { IsPersistent=false, ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(30) });
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(PlatformAdminStore.Scheme);
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    public IActionResult Index(string? search)
    {
        ViewBag.Search = search;
        return View(store.Dashboard(search));
    }

    [HttpGet]
    public IActionResult Company(int id)
    {
        var detail=store.Detail(id);
        return detail is null ? NotFound() : View(detail);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult EditTrial(CompanyTrialEdit model) => CompanySave(model.CompanyId,
        () => store.SetTrial(model, User.Identity!.Name!));

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult ActivatePaid(CompanyPaidEdit model) => CompanySave(model.CompanyId,
        () => store.ActivatePaid(model, User.Identity!.Name!));

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult SetEnabled(int companyId,int revision,bool enabled,string reason) => CompanySave(companyId,
        () => store.SetEnabled(companyId, revision, enabled, reason, User.Identity!.Name!));

    private IActionResult CompanySave(int id,Action change)
    {
        Save(change);
        return RedirectToAction(nameof(Company),new { id });
    }

    private void Save(Action change)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = string.Join(" ",ModelState.Values.SelectMany(v=>v.Errors).Select(e=>string.IsNullOrEmpty(e.ErrorMessage)?"Check the submitted values.":e.ErrorMessage));
            return;
        }
        try { change(); TempData["Success"]="Changes saved."; }
        catch(InvalidOperationException ex) { TempData["Error"]=ex.Message; }
        catch(SqlException ex) { logger.LogError(ex,"Super admin change failed"); TempData["Error"]="The change could not be saved. Please reload and try again."; }
    }

    [HttpGet]
    public IActionResult Requests() => View(store.Requests());

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult UpdateRequest(int id,int revision,string status,string reason)
    {
        Save(()=>store.UpdateRequest(id,revision,status,reason,User.Identity!.Name!));
        return RedirectToAction(nameof(Requests));
    }

    [HttpGet]
    public IActionResult Configuration()
    {
        ViewData["ErpNextSettings"]=HttpContext.RequestServices.GetRequiredService<ErpNextGstSettingsStore>().Settings();
        return View(store.Settings());
    }

    [HttpPost,ValidateAntiForgeryToken]
    public IActionResult ErpNextConfiguration(ErpNextGstSettingsModel model,string reason)
    {
        Save(()=>HttpContext.RequestServices.GetRequiredService<ErpNextGstSettingsStore>().Save(model,User.Identity!.Name!,reason));
        return RedirectToAction(nameof(Configuration));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult Configuration(PlatformSettingsModel model,string reason)
    {
        if(Request.Form.ContainsKey("PlanDetailsSubmitted") && model.PlanDetails.Count==0)ModelState.AddModelError("PlanDetails","Keep at least one paid plan.");
        Save(()=>store.SaveSettings(model,User.Identity!.Name!,reason));
        return RedirectToAction(nameof(Configuration));
    }

    [HttpGet]
    public IActionResult Audit() => View(store.History());

    [HttpGet]
    public IActionResult Security() => View(new PlatformPasswordChange());

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Security(PlatformPasswordChange model)
    {
        if(!ModelState.IsValid)return View(model);
        try { store.ChangePassword(int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!),model.CurrentPassword,model.NewPassword); }
        catch(InvalidOperationException ex) { ModelState.AddModelError("",ex.Message); return View(model); }
        await HttpContext.SignOutAsync(PlatformAdminStore.Scheme);
        TempData["Success"]="Password changed. Sign in again.";
        return RedirectToAction(nameof(Login));
    }
}
