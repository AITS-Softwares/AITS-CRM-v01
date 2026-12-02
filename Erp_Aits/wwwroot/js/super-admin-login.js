const adminPassword = document.getElementById("Password");
const adminPasswordToggle = document.getElementById("admin-password-toggle");
adminPasswordToggle.hidden = false;
adminPasswordToggle.addEventListener("click", () => {
    const show = adminPassword.type === "password";
    adminPassword.type = show ? "text" : "password";
    adminPasswordToggle.setAttribute("aria-pressed", String(show));
    adminPasswordToggle.setAttribute("aria-label", show ? "Hide password" : "Show password");
});
