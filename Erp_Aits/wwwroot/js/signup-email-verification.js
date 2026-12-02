(() => {
    const form = document.getElementById("trial-signup");
    const email = form.elements.namedItem("OfficialEmail");
    const sendButton = document.getElementById("send-signup-otp");
    const resendButton = document.getElementById("resend-signup-otp");
    const confirmButton = document.getElementById("confirm-signup-otp");
    const code = document.getElementById("signup-email-code");
    const panel = document.getElementById("signup-otp-panel");
    const status = document.getElementById("signup-email-status");
    const createButton = document.getElementById("create-company");
    const help = document.getElementById("create-company-help");
    const normalized = value => value.trim().toLowerCase();
    let verifiedEmail = normalized(form.dataset.verifiedEmail || "");
    let verifiedUntil = Date.parse(form.dataset.verifiedUntil || "") || 0;
    let sentEmail = "";
    let cooldownEmail = "";
    let resendAt = 0;
    let busy = false;
    sendButton.hidden = false;

    function verified() {
        return verifiedEmail !== "" && normalized(email.value) === verifiedEmail && Date.now() < verifiedUntil;
    }
    function message(text, state = "") {
        status.textContent = text;
        status.dataset.state = state;
    }
    function refresh() {
        if (verifiedEmail && Date.now() >= verifiedUntil) {
            verifiedEmail = "";
            sentEmail = "";
            message("Email verification expired. Verify your email again.", "error");
        }
        const valid = verified();
        const remaining = normalized(email.value) === cooldownEmail ? Math.max(0, Math.ceil((resendAt - Date.now()) / 1000)) : 0;
        createButton.disabled = !valid || busy;
        help.textContent = valid ? "Your trial starts when you create your company." : "Verify your email before creating your company.";
        const codeSent = sentEmail !== "" && sentEmail === normalized(email.value);
        sendButton.disabled = busy || valid || codeSent || remaining > 0;
        sendButton.dataset.verified = String(valid);
        sendButton.textContent = valid ? "✓ Verified" : codeSent ? "Code sent" : "Verify email";
        resendButton.disabled = busy || valid || remaining > 0;
        resendButton.textContent = remaining > 0 ? `Resend code (${remaining}s)` : "Resend code";
        confirmButton.disabled = busy;
    }
    async function post(url, values) {
        const token = form.querySelector('input[name="__RequestVerificationToken"]').value;
        const response = await fetch(url, {
            method: "POST", credentials: "same-origin",
            headers: { "Content-Type": "application/x-www-form-urlencoded", "Accept": "application/json" },
            body: new URLSearchParams({ ...values, __RequestVerificationToken: token })
        });
        if (!response.ok) throw new Error(response.status === 429 ? "Too many requests. Please wait a minute and try again." : "Request failed. Please refresh the page and try again.");
        return response.json();
    }
    email.addEventListener("input", () => {
        if (normalized(email.value) !== verifiedEmail) { verifiedEmail = ""; verifiedUntil = 0; }
        if (normalized(email.value) !== sentEmail) { sentEmail = ""; panel.hidden = true; code.disabled = true; code.value = ""; }
        message(""); refresh();
    });
    async function requestCode() {
        if (!email.reportValidity() || busy) return;
        if (normalized(email.value) === cooldownEmail && Date.now() < resendAt) return;
        busy = true; refresh(); email.readOnly = true;
        message("Sending verification code…");
        try {
            const current = normalized(email.value);
            const result = await post(form.dataset.sendOtpUrl, { Email: current });
            if (result.resendAfterSeconds > 0) { cooldownEmail = current; resendAt = Date.now() + result.resendAfterSeconds * 1000; }
            message(result.message, result.success ? "" : "error");
            if (result.success) {
                sentEmail = current; verifiedEmail = ""; verifiedUntil = 0;
                panel.hidden = false; code.disabled = false; code.value = ""; code.focus();
            }
        } catch (error) { message(error.message, "error"); }
        finally { busy = false; email.readOnly = false; refresh(); }
    }
    sendButton.addEventListener("click", requestCode);
    resendButton.addEventListener("click", requestCode);
    confirmButton.addEventListener("click", async () => {
        if (busy) return;
        if (!/^[0-9]{6}$/.test(code.value)) { message("Enter the 6-digit code from your email.", "error"); code.focus(); return; }
        busy = true; refresh(); email.readOnly = true;
        message("Verifying email…");
        try {
            const result = await post(form.dataset.verifyOtpUrl, { Email: normalized(email.value), Code: code.value });
            message(result.message, result.success ? "success" : "error");
            if (result.success && result.verified) {
                verifiedEmail = normalized(result.email);
                // Database datetime values are UTC; older serializers can omit the Z suffix.
                const expiry = result.verifiedUntilUtc;
                verifiedUntil = Date.parse(/(Z|[+-]\d{2}:\d{2})$/.test(expiry) ? expiry : expiry + "Z");
                panel.hidden = true; code.disabled = true; code.value = "";
            }
        } catch (error) { message(error.message, "error"); }
        finally { busy = false; email.readOnly = false; refresh(); }
    });
    code.addEventListener("keydown", event => {
        if (event.key === "Enter") { event.preventDefault(); confirmButton.click(); }
    });
    form.addEventListener("submit", event => {
        if (!verified()) { event.preventDefault(); message("Verify your official email before creating the company.", "error"); }
    });
    if (verified()) message("Email verified. Complete your details and create your company.", "success");
    refresh(); window.setInterval(refresh, 1000);
})();
