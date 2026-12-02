# Runs in Windows PowerShell 5.1 and PowerShell 7. Generates SQL; never connects to the database.
param(
    [Parameter(Mandatory = $true)][string]$Email,
    [System.Security.SecureString]$Password
)
$ErrorActionPreference = 'Stop'
$adminEmail = $Email.Trim().ToLowerInvariant()
$parsedEmail = [System.Net.Mail.MailAddress]::new($adminEmail)
if ($parsedEmail.Address -ne $adminEmail -or $adminEmail.Length -gt 320) { throw 'Enter a valid email address.' }
if ($null -eq $Password) { $Password = Read-Host 'Super admin password (8-100 characters)' -AsSecureString }
$passwordPointer = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Password)
try {
    $plainPassword = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($passwordPointer)
    if ($plainPassword.Length -lt 8 -or $plainPassword.Length -gt 100) { throw 'Use a password between 8 and 100 characters.' }
    $passwordSalt = New-Object byte[] 16
    $randomGenerator = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $randomGenerator.GetBytes($passwordSalt) } finally { $randomGenerator.Dispose() }
    $derivation = [System.Security.Cryptography.Rfc2898DeriveBytes]::new(
        $plainPassword, $passwordSalt, 100000, [System.Security.Cryptography.HashAlgorithmName]::SHA512)
    try { $subkey = $derivation.GetBytes(32) } finally { $derivation.Dispose() }
    # ASP.NET Core Identity V3: marker, PRF=HMACSHA512, iterations=100000, salt length=16.
    [byte[]]$formatted = @(1,0,0,0,2,0,1,134,160,0,0,0,16) + $passwordSalt + $subkey
    $passwordHash = [Convert]::ToBase64String($formatted)
    $sqlEmail = $adminEmail.Replace("'", "''")
    @"
-- Run in the CRM database after 006_AddPlatformAdministration.sql.
-- This contains a password hash, never the plaintext password.
INSERT INTO dbo.PlatformAdmins (Email, PasswordHash, SecurityStamp, IsActive)
VALUES (N'$sqlEmail', N'$passwordHash', NEWID(), 1);
"@
}
finally {
    [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($passwordPointer)
    $plainPassword = $null
    if ($passwordSalt) { [Array]::Clear($passwordSalt, 0, $passwordSalt.Length) }
    if ($subkey) { [Array]::Clear($subkey, 0, $subkey.Length) }
    if ($formatted) { [Array]::Clear($formatted, 0, $formatted.Length) }
}
