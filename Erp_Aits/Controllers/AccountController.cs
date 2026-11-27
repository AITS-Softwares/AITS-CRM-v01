using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Net.Mail;
using Erp_Aits.Models;

namespace Erp_Aits.Controllers
{
    public class AccountController : Controller
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<AccountController> _logger;
        private readonly IWebHostEnvironment _environment;

        public AccountController(IConfiguration configuration, ILogger<AccountController> logger, IWebHostEnvironment environment)
        {
            _configuration = configuration;
            _logger = logger;
            _environment = environment;
        }

        private string GetConnectionString()
        {
            return _configuration.GetConnectionString("DefaultConnection");
        }

        private string HashPassword(string password)
        {
            string salt = _configuration["AppSettings:Salt"] ?? "DefaultSalt";
            using (SHA256 sha256 = SHA256.Create())
            {
                string saltedPassword = password + salt;
                byte[] bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(saltedPassword));
                return Convert.ToBase64String(bytes);
            }
        }

        private bool VerifyPassword(string password, string storedHash)
        {
            string hash = HashPassword(password);
            return hash == storedHash;
        }

        // GET: Account/Login
        [HttpGet]
        public IActionResult Login()
        {
            // Check if user is already logged in
            if (HttpContext.Session.GetString("UserId") != null ||
                HttpContext.Session.GetString("CompanyId") != null)
            {
                if ((HttpContext.Session.GetString("LoginType") ?? "") == "User" &&
                    int.TryParse(HttpContext.Session.GetString("UserId"), out var existingUserId))
                    return RedirectToFirstAccessiblePage(existingUserId);
                return RedirectToAction("Index", "Home");
            }

            // Check for remember me cookie
            var emailCookie = Request.Cookies["RememberEmail"];
            if (!string.IsNullOrEmpty(emailCookie))
            {
                ViewBag.RememberLoginType = Request.Cookies["RememberLoginType"] ?? "company";
                var model = new LoginModel
                {
                    Email = emailCookie,
                    RememberMe = true
                };
                return View(model);
            }

            return View();
        }

        // POST: Account/CompanyLogin
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult CompanyLogin([Bind("Email,Password,RememberMe")] LoginModel model)
        {
            if (!ModelState.IsValid)
            {
                return View("Login", model);
            }

            try
            {
                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = @"SELECT Id, CompanyName, ContactPersonName, OfficialEmail, 
                                            PasswordHash, IsActive 
                                     FROM Companies 
                                     WHERE OfficialEmail = @Email";

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Email", model.Email);
                        conn.Open();

                        using (SqlDataReader reader = cmd.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                int companyId = reader.GetInt32(0);
                                string companyName = reader.GetString(1);
                                string contactPerson = reader.GetString(2);
                                string email = reader.GetString(3);
                                string storedHash = reader.GetString(4);
                                bool isActive = reader.GetBoolean(5);

                                if (!isActive)
                                {
                                    ModelState.AddModelError("", "Your company account is deactivated. Please contact support.");
                                    return View("Login", model);
                                }

                                if (VerifyPassword(model.Password, storedHash))
                                {
                                    // Set session for Company
                                    HttpContext.Session.SetString("CompanyId", companyId.ToString());
                                    HttpContext.Session.SetString("CompanyName", companyName);
                                    HttpContext.Session.SetString("ContactPerson", contactPerson);
                                    HttpContext.Session.SetString("Email", email);
                                    HttpContext.Session.SetString("LoginType", "Company");
                                    HttpContext.Session.SetString("UserRole", "Admin"); // Company acts as Admin

                                    UpdateCompanyLastLogin(companyId);

                                    if (model.RememberMe)
                                    {
                                        CookieOptions options = new CookieOptions
                                        {
                                            Expires = DateTime.Now.AddDays(30),
                                            MaxAge = TimeSpan.FromDays(30),
                                            HttpOnly = true,
                                            Secure = Request.IsHttps,
                                            SameSite = SameSiteMode.Lax,
                                            IsEssential = true,
                                            Path = "/"
                                        };
                                        Response.Cookies.Append("RememberEmail", model.Email, options);
                                        Response.Cookies.Append("RememberLoginType", "company", options);
                                    }
                                    else
                                    {
                                        Response.Cookies.Delete("RememberEmail");
                                        Response.Cookies.Delete("RememberLoginType");
                                    }

                                    _logger.LogInformation($"Company {email} logged in successfully.");
                                    TempData["Success"] = $"Welcome back, {companyName}!";

                                    return RedirectToAction("Index", "Home");
                                }
                                else
                                {
                                    ModelState.AddModelError("", "Invalid email or password.");
                                }
                            }
                            else
                            {
                                ModelState.AddModelError("", "Invalid email or password.");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error during company login for email: {model.Email}");
                ModelState.AddModelError("", "An error occurred during login. Please try again.");
            }

            return View("Login", model);
        }

        // POST: Account/UserLogin
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult UserLogin([Bind("Email,Password,RememberMe")] LoginModel model)
        {
            if (!ModelState.IsValid)
            {
                return View("Login", model);
            }

            try
            {
                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = @"SELECT Id, Name, Email, PasswordHash, Role, IsActive, OnLeave, CompanyId 
                                     FROM Users 
                                     WHERE Email = @Email AND IsDeleted = 0";

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Email", model.Email);
                        conn.Open();

                        using (SqlDataReader reader = cmd.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                int userId = reader.GetInt32(0);
                                string name = reader.GetString(1);
                                string email = reader.GetString(2);
                                string storedHash = reader.GetString(3);
                                string role = reader.GetString(4);
                                bool isActive = reader.GetBoolean(5);
                                bool onLeave = reader.GetBoolean(6);
                                int? companyId = reader.IsDBNull(7) ? null : reader.GetInt32(7);

                                if (!isActive)
                                {
                                    ModelState.AddModelError("", "Your account is deactivated. Please contact administrator.");
                                    return View("Login", model);
                                }

                                if (onLeave)
                                {
                                    ModelState.AddModelError("", "Your account is on leave. Please contact administrator.");
                                    return View("Login", model);
                                }

                                if (VerifyPassword(model.Password, storedHash))
                                {
                                    // Set session for User
                                    HttpContext.Session.SetString("UserId", userId.ToString());
                                    HttpContext.Session.SetString("UserName", name);
                                    HttpContext.Session.SetString("UserEmail", email);
                                    HttpContext.Session.SetString("UserRole", role);
                                    HttpContext.Session.SetString("LoginType", "User");
                                    if (companyId.HasValue)
                                    {
                                        HttpContext.Session.SetString("CompanyId", companyId.Value.ToString());
                                    }

                                    UpdateUserLastLogin(userId);

                                    if (model.RememberMe)
                                    {
                                        CookieOptions options = new CookieOptions
                                        {
                                            Expires = DateTime.Now.AddDays(30),
                                            MaxAge = TimeSpan.FromDays(30),
                                            HttpOnly = true,
                                            Secure = Request.IsHttps,
                                            SameSite = SameSiteMode.Lax,
                                            IsEssential = true,
                                            Path = "/"
                                        };
                                        Response.Cookies.Append("RememberEmail", model.Email, options);
                                        Response.Cookies.Append("RememberLoginType", "user", options);
                                    }
                                    else
                                    {
                                        Response.Cookies.Delete("RememberEmail");
                                        Response.Cookies.Delete("RememberLoginType");
                                    }

                                    _logger.LogInformation($"User {email} logged in successfully.");
                                    TempData["Success"] = $"Welcome back, {name}!";

                                    return role.Equals("Admin", StringComparison.OrdinalIgnoreCase)
                                        ? RedirectToAction("Index", "Home")
                                        : RedirectToFirstAccessiblePage(userId);
                                }
                                else
                                {
                                    ModelState.AddModelError("", "Invalid email or password.");
                                }
                            }
                            else
                            {
                                ModelState.AddModelError("", "Invalid email or password.");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error during user login for email: {model.Email}");
                ModelState.AddModelError("", "An error occurred during login. Please try again.");
            }

            return View("Login", model);
        }

        [HttpGet]
        public IActionResult ForgotPassword()
        {
            return View(new ForgotPasswordViewModel());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ForgotPassword(ForgotPasswordViewModel model)
        {
            if (!ModelState.IsValid) return View(model);

            try
            {
                var accountType = string.Equals(model.AccountType, "User", StringComparison.OrdinalIgnoreCase) ? "User" : "Company";
                var email = model.Email.Trim();
                using var conn = new SqlConnection(GetConnectionString());
                conn.Open();
                EnsurePasswordResetTable(conn);

                var lookupSql = accountType == "User"
                    ? "SELECT COUNT(1) FROM Users WHERE Email=@Email AND IsDeleted=0"
                    : "SELECT COUNT(1) FROM Companies WHERE OfficialEmail=@Email";
                using var lookup = new SqlCommand(lookupSql, conn);
                lookup.Parameters.AddWithValue("@Email", email);
                var exists = Convert.ToInt32(lookup.ExecuteScalar()) > 0;

                if (exists)
                {
                    var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    var tokenHash = HashResetToken(token);
                    using var transaction = conn.BeginTransaction();
                    using (var expire = new SqlCommand("UPDATE PasswordResetTokens SET IsUsed=1 WHERE Email=@Email AND AccountType=@AccountType AND IsUsed=0", conn, transaction))
                    {
                        expire.Parameters.AddWithValue("@Email", email);
                        expire.Parameters.AddWithValue("@AccountType", accountType);
                        expire.ExecuteNonQuery();
                    }
                    using (var insert = new SqlCommand(@"INSERT INTO PasswordResetTokens(Email,AccountType,TokenHash,ExpiresAt,IsUsed,CreatedAt)
                            VALUES(@Email,@AccountType,@TokenHash,DATEADD(MINUTE,30,GETDATE()),0,GETDATE())", conn, transaction))
                    {
                        insert.Parameters.AddWithValue("@Email", email);
                        insert.Parameters.AddWithValue("@AccountType", accountType);
                        insert.Parameters.AddWithValue("@TokenHash", tokenHash);
                        insert.ExecuteNonQuery();
                    }
                    transaction.Commit();

                    var resetUrl = Url.Action(nameof(ResetPassword), "Account", new { token }, Request.Scheme)!;
                    try
                    {
                        SendPasswordResetEmail(email, resetUrl);
                    }
                    catch (Exception emailException) when (_environment.IsDevelopment())
                    {
                        _logger.LogWarning(emailException, "SMTP unavailable; showing local development reset link for {Email}", email);
                        TempData["ResetLink"] = resetUrl;
                    }
                }

                TempData["Success"] = "If that account exists, a password reset link has been sent. The link is valid for 30 minutes.";
                return RedirectToAction(nameof(ForgotPassword));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to process password reset request for {Email}", model.Email);
                ModelState.AddModelError("", "We could not send the reset email right now. Please check the email settings and try again.");
                return View(model);
            }
        }

        [HttpGet]
        public IActionResult ResetPassword(string token)
        {
            if (string.IsNullOrWhiteSpace(token) || !IsResetTokenValid(token))
            {
                TempData["Error"] = "This password reset link is invalid or has expired.";
                return RedirectToAction(nameof(ForgotPassword));
            }
            return View(new ResetPasswordViewModel { Token = token });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ResetPassword(ResetPasswordViewModel model)
        {
            if (!ModelState.IsValid) return View(model);
            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            EnsurePasswordResetTable(conn);
            using var transaction = conn.BeginTransaction();
            try
            {
                string email;
                string accountType;
                using (var find = new SqlCommand(@"SELECT TOP 1 Email,AccountType FROM PasswordResetTokens WITH (UPDLOCK,ROWLOCK)
                        WHERE TokenHash=@TokenHash AND IsUsed=0 AND ExpiresAt>GETDATE()", conn, transaction))
                {
                    find.Parameters.AddWithValue("@TokenHash", HashResetToken(model.Token));
                    using var reader = find.ExecuteReader();
                    if (!reader.Read())
                    {
                        ModelState.AddModelError("", "This password reset link is invalid or has expired.");
                        transaction.Rollback();
                        return View(model);
                    }
                    email = reader.GetString(0);
                    accountType = reader.GetString(1);
                }

                var updateSql = accountType == "User"
                    ? "UPDATE Users SET PasswordHash=@PasswordHash,ModifiedDate=GETDATE() WHERE Email=@Email AND IsDeleted=0"
                    : "UPDATE Companies SET PasswordHash=@PasswordHash WHERE OfficialEmail=@Email";
                using (var update = new SqlCommand(updateSql, conn, transaction))
                {
                    update.Parameters.AddWithValue("@PasswordHash", HashPassword(model.Password));
                    update.Parameters.AddWithValue("@Email", email);
                    update.ExecuteNonQuery();
                }
                using (var used = new SqlCommand("UPDATE PasswordResetTokens SET IsUsed=1 WHERE TokenHash=@TokenHash", conn, transaction))
                {
                    used.Parameters.AddWithValue("@TokenHash", HashResetToken(model.Token));
                    used.ExecuteNonQuery();
                }
                transaction.Commit();
                TempData["Success"] = "Password updated successfully. You can now sign in.";
                return RedirectToAction(nameof(Login));
            }
            catch (Exception ex)
            {
                transaction.Rollback();
                _logger.LogError(ex, "Unable to reset password");
                ModelState.AddModelError("", "Unable to reset the password. Please try again.");
                return View(model);
            }
        }

        // GET: Account/Logout
        [HttpGet]
        public IActionResult Logout()
        {
            try
            {
                HttpContext.Session.Clear();
                TempData["Success"] = "You have been logged out successfully.";
                _logger.LogInformation("User logged out successfully.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during logout");
            }

            return RedirectToAction("Login");
        }

        // GET: Account/Register
        [HttpGet]
        public IActionResult Register()
        {
            return View();
        }

        // POST: Account/Register
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult Register(Company model)
        {
            if (ModelState.IsValid)
            {
                try
                {
                    if (CompanyEmailExists(model.OfficialEmail))
                    {
                        ModelState.AddModelError("OfficialEmail", "Email is already registered.");
                        return View(model);
                    }

                    using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                    {
                        string query = @"INSERT INTO Companies (
                            CompanyName, ContactPersonName, OfficialEmail, PhoneNumber,
                            CompanyAddress, GSTNumber, CompanyType, PANNumber, PasswordHash
                        ) VALUES (
                            @CompanyName, @ContactPersonName, @OfficialEmail, @PhoneNumber,
                            @CompanyAddress, @GSTNumber, @CompanyType, @PANNumber, @PasswordHash
                        );
                        SELECT SCOPE_IDENTITY();";

                        using (SqlCommand cmd = new SqlCommand(query, conn))
                        {
                            string passwordHash = HashPassword(model.Password);

                            cmd.Parameters.AddWithValue("@CompanyName", model.CompanyName);
                            cmd.Parameters.AddWithValue("@ContactPersonName", model.ContactPersonName);
                            cmd.Parameters.AddWithValue("@OfficialEmail", model.OfficialEmail);
                            cmd.Parameters.AddWithValue("@PhoneNumber", model.PhoneNumber);
                            cmd.Parameters.AddWithValue("@CompanyAddress", model.CompanyAddress);
                            cmd.Parameters.AddWithValue("@GSTNumber", string.IsNullOrEmpty(model.GSTNumber) ? DBNull.Value : (object)model.GSTNumber);
                            cmd.Parameters.AddWithValue("@CompanyType", model.CompanyType);
                            cmd.Parameters.AddWithValue("@PANNumber", model.PANNumber);
                            cmd.Parameters.AddWithValue("@PasswordHash", passwordHash);

                            conn.Open();
                            int newId = Convert.ToInt32(cmd.ExecuteScalar());

                            if (newId > 0)
                            {
                                TempData["Success"] = "Registration successful! Please login.";
                                return RedirectToAction("Login");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error during registration");
                    ModelState.AddModelError("", "An error occurred during registration. Please try again.");
                }
            }

            return View(model);
        }

        // GET: Account/AccessDenied
        public IActionResult AccessDenied()
        {
            return View();
        }

        private IActionResult RedirectToFirstAccessiblePage(int userId)
        {
            using var connection = new SqlConnection(GetConnectionString());
            connection.Open();
            using var command = new SqlCommand(@"SELECT TOP 1 p.ControllerName, p.ActionName
                FROM UserPermissions up
                INNER JOIN Permissions p ON p.Id=up.PermissionId
                WHERE up.UserId=@UserId AND up.CanView=1 AND p.IsActive=1 AND p.MenuOrder IS NOT NULL
                ORDER BY p.MenuOrder, p.Id", connection);
            command.Parameters.AddWithValue("@UserId", userId);
            using var reader = command.ExecuteReader();
            if (reader.Read())
                return RedirectToAction(reader["ActionName"].ToString() ?? "Index", reader["ControllerName"].ToString() ?? "Home");
            return RedirectToAction(nameof(AccessDenied));
        }

        // Helper Methods
        private void EnsurePasswordResetTable(SqlConnection conn)
        {
            using var command = new SqlCommand(@"IF OBJECT_ID('PasswordResetTokens','U') IS NULL
                BEGIN
                    CREATE TABLE PasswordResetTokens(
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        Email NVARCHAR(256) NOT NULL,
                        AccountType NVARCHAR(20) NOT NULL,
                        TokenHash CHAR(64) NOT NULL,
                        ExpiresAt DATETIME2 NOT NULL,
                        IsUsed BIT NOT NULL DEFAULT 0,
                        CreatedAt DATETIME2 NOT NULL DEFAULT GETDATE()
                    );
                    CREATE UNIQUE INDEX IX_PasswordResetTokens_TokenHash ON PasswordResetTokens(TokenHash);
                END", conn);
            command.ExecuteNonQuery();
        }

        private static string HashResetToken(string token)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        }

        private bool IsResetTokenValid(string token)
        {
            using var conn = new SqlConnection(GetConnectionString());
            conn.Open();
            EnsurePasswordResetTable(conn);
            using var command = new SqlCommand("SELECT COUNT(1) FROM PasswordResetTokens WHERE TokenHash=@TokenHash AND IsUsed=0 AND ExpiresAt>GETDATE()", conn);
            command.Parameters.AddWithValue("@TokenHash", HashResetToken(token));
            return Convert.ToInt32(command.ExecuteScalar()) > 0;
        }

        private void SendPasswordResetEmail(string email, string resetUrl)
        {
            var sender = _configuration["EmailSettings:User"] ?? throw new InvalidOperationException("Email sender is not configured.");
            var password = _configuration["EmailSettings:Password"] ?? throw new InvalidOperationException("Email password is not configured.");
            using var message = new MailMessage(sender, email)
            {
                Subject = "Reset your ConversIQ password",
                IsBodyHtml = true,
                Body = $@"<div style='font-family:Segoe UI,Arial;max-width:560px;margin:auto;padding:28px;border:1px solid #e5e7eb;border-radius:18px'>
                    <h2 style='color:#3346d3'>ConversIQ password reset</h2>
                    <p style='color:#475569;line-height:1.6'>We received a request to reset your password. This secure link expires in 30 minutes.</p>
                    <p><a href='{WebUtility.HtmlEncode(resetUrl)}' style='display:inline-block;padding:12px 20px;border-radius:10px;color:#fff;background:#5865f2;text-decoration:none;font-weight:700'>Reset password</a></p>
                    <p style='color:#94a3b8;font-size:12px'>If you did not request this, you can safely ignore this email.</p></div>"
            };
            using var smtp = new SmtpClient("smtp.gmail.com", 587)
            {
                EnableSsl = true,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(sender, password),
                Timeout = 20000
            };
            smtp.Send(message);
        }

        private bool CompanyEmailExists(string email)
        {
            using (SqlConnection conn = new SqlConnection(GetConnectionString()))
            {
                string query = "SELECT COUNT(*) FROM Companies WHERE OfficialEmail = @Email";
                using (SqlCommand cmd = new SqlCommand(query, conn))
                {
                    cmd.Parameters.AddWithValue("@Email", email);
                    conn.Open();
                    int count = Convert.ToInt32(cmd.ExecuteScalar());
                    return count > 0;
                }
            }
        }

        private void UpdateCompanyLastLogin(int companyId)
        {
            try
            {
                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = "UPDATE Companies SET LastLoginDate = GETDATE() WHERE Id = @Id";
                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Id", companyId);
                        conn.Open();
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Failed to update last login for company ID: {companyId}");
            }
        }

        private void UpdateUserLastLogin(int userId)
        {
            try
            {
                using (SqlConnection conn = new SqlConnection(GetConnectionString()))
                {
                    string query = @"UPDATE Users SET 
                                    ModifiedDate = GETDATE() 
                                    WHERE Id = @Id";

                    using (SqlCommand cmd = new SqlCommand(query, conn))
                    {
                        cmd.Parameters.AddWithValue("@Id", userId);
                        conn.Open();
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Failed to update last login for user ID: {userId}");
            }
        }
    }
}
