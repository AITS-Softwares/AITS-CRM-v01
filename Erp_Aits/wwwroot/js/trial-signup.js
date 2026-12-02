const signupForm = document.getElementById("trial-signup");
const tabList = signupForm.querySelector(".signup-tabs");
const tabs = Array.from(tabList.querySelectorAll("button"));
const panels = tabs.map(tab => document.getElementById(tab.getAttribute("aria-controls")));
const next = signupForm.querySelector("[data-next]");
const back = signupForm.querySelector("[data-back]");
let selected = 0;

function showStep(index, focusTab = false) {
    selected = index;
    const companyComplete = Array.from(panels[0].querySelectorAll("input, select")).every(field => field.checkValidity());
    tabs[0].textContent = companyComplete ? "✓ Company details" : "1 · Company details";
    tabs[0].classList.toggle("is-complete", companyComplete);
    tabs.forEach((tab, position) => {
        const active = position === index;
        tab.setAttribute("aria-selected", String(active));
        tab.tabIndex = active ? 0 : -1;
        panels[position].hidden = !active;
    });

    if (focusTab) tabs[index].focus();
}

function validateStep(index) {
    const invalid = Array.from(panels[index].querySelectorAll("input, select"))
        .find(field => !field.checkValidity());
    if (!invalid) return true;

    showStep(index);
    invalid.reportValidity();
    return false;
}

function advance() {
    if (validateStep(0)) showStep(1, true);
}

tabList.setAttribute("role", "tablist");
tabs.forEach((tab, index) => {
    tab.setAttribute("role", "tab");
    panels[index].setAttribute("role", "tabpanel");
    tab.addEventListener("click", () => showStep(index));
    tab.addEventListener("keydown", event => {
        const target = {
            ArrowLeft: 1 - index,
            ArrowRight: 1 - index,
            Home: 0,
            End: 1
        }[event.key];
        if (target === undefined) return;

        event.preventDefault();
        showStep(target, true);
    });
});

signupForm.noValidate = true;
signupForm.classList.add("signup-enhanced");
tabList.hidden = false;
next.hidden = false;
back.hidden = false;
next.addEventListener("click", advance);
back.addEventListener("click", () => showStep(0, true));

const invalidStep = panels.findIndex(panel => panel.querySelector(".field-validation-error"));
showStep(invalidStep < 0 ? 0 : invalidStep);

const password = signupForm.elements.namedItem("Password");
const confirmation = signupForm.elements.namedItem("ConfirmPassword");
const matchStatus = document.getElementById("password-match-status");
const strengthMeter = document.getElementById("signup-password-strength");
function checkPasswordConfirmation() {
    const hasNumber = /[0-9]/.test(password.value);
    const hasSymbol = /[^\p{L}\p{N}\s]/u.test(password.value);
    const passwordValid = password.value.length >= 8 && hasNumber && hasSymbol;
    password.setCustomValidity(password.value && !passwordValid ? "Use at least 8 characters, with a number and a symbol." : "");
    const strength = password.value ? Number(password.value.length >= 8) + Number(hasNumber) + Number(hasSymbol) + Number(password.value.length >= 12) : 0;
    strengthMeter.dataset.strength = String(strength);
    strengthMeter.setAttribute("aria-valuenow", String(strength));
    strengthMeter.setAttribute("aria-valuetext", password.value ? ["Very weak", "Weak", "Fair", "Good", "Strong"][strength] : "Not entered");
    const hasConfirmation = confirmation.value.length > 0;
    const mismatch = hasConfirmation && password.value !== confirmation.value;
    confirmation.setCustomValidity(mismatch ? "Password and confirmation password do not match." : "");
    confirmation.setAttribute("aria-invalid", String(mismatch));
    matchStatus.textContent = !hasConfirmation ? "" : mismatch ? "Passwords do not match." : "Passwords match.";
    matchStatus.dataset.state = !hasConfirmation ? "" : mismatch ? "mismatch" : "match";
}

password.addEventListener("input", checkPasswordConfirmation);
confirmation.addEventListener("input", checkPasswordConfirmation);
password.addEventListener("change", checkPasswordConfirmation);
confirmation.addEventListener("change", checkPasswordConfirmation);
checkPasswordConfirmation();

signupForm.querySelectorAll("[data-password-toggle]").forEach(button => {
    const input = signupForm.elements.namedItem(button.dataset.passwordToggle);
    const label = input === confirmation ? "confirmation password" : "password";
    button.hidden = false;
    button.addEventListener("click", () => {
        const show = input.type === "password";
        input.type = show ? "text" : "password";
        button.setAttribute("aria-pressed", String(show));
        button.setAttribute("aria-label", `${show ? "Hide" : "Show"} ${label}`);
    });
});
signupForm.addEventListener("submit", event => {
    if (selected === 0) {
        event.preventDefault();
        advance();
        return;
    }

    checkPasswordConfirmation();
    if (!validateStep(0) || !validateStep(1)) event.preventDefault();
});
