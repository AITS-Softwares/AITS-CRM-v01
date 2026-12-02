document.querySelectorAll("[data-shift-days]").forEach(button => {
    button.addEventListener("click", () => {
        const input = document.getElementById("trial-expiry");
        const date = input.value ? new Date(input.value + "Z") : new Date();
        date.setUTCDate(date.getUTCDate() + Number(button.dataset.shiftDays));
        input.value = date.toISOString().slice(0, 16);
        input.focus();
    });
});

const smtpPasswordToggle = document.querySelector("[data-smtp-password-toggle]");
if (smtpPasswordToggle) {
    const smtpPassword = document.getElementById("SmtpPassword");
    smtpPasswordToggle.hidden = false;
    smtpPasswordToggle.addEventListener("click", () => {
        const show = smtpPassword.type === "password";
        smtpPassword.type = show ? "text" : "password";
        smtpPasswordToggle.setAttribute("aria-pressed", String(show));
        smtpPasswordToggle.setAttribute("aria-label", show ? "Hide app password" : "Show app password");
    });
}

const adminMenu = document.querySelector("[data-admin-menu]");
if (adminMenu) {
    const navigation = document.getElementById("admin-navigation");
    const backdrop = document.querySelector("[data-admin-menu-close]");
    function closeNavigation(returnFocus = true) {
        document.body.classList.remove("admin-nav-open");
        backdrop.hidden = true;
        adminMenu.setAttribute("aria-expanded", "false");
        adminMenu.setAttribute("aria-label", "Open navigation");
        if (returnFocus) adminMenu.focus();
    }
    adminMenu.addEventListener("click", () => {
        if (document.body.classList.contains("admin-nav-open")) { closeNavigation(); return; }
        document.body.classList.add("admin-nav-open");
        backdrop.hidden = false;
        adminMenu.setAttribute("aria-expanded", "true");
        adminMenu.setAttribute("aria-label", "Close navigation");
        navigation.querySelector("nav a").focus();
    });
    backdrop.addEventListener("click", () => closeNavigation());
    document.addEventListener("keydown", event => {
        if (!document.body.classList.contains("admin-nav-open")) return;
        if (event.key === "Escape") { closeNavigation(); return; }
        if (event.key !== "Tab") return;
        const controls = Array.from(navigation.querySelectorAll("a[href],button:not([disabled])"));
        const first = controls[0];
        const last = controls[controls.length - 1];
        if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
        else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
    });
    window.matchMedia("(min-width: 641px)").addEventListener("change", event => {
        if (event.matches) closeNavigation(false);
    });
}

document.querySelectorAll(".configuration-list-editor").forEach(editor => {
    const plans = editor.dataset.listKind === "plans";
    const source = editor.querySelector("[data-list-source]");
    const list = editor.querySelector("[data-list-rows]");
    const addButton = editor.querySelector("[data-list-add]");
    const feedback = editor.querySelector("[data-list-feedback]");
    const rows = [];

    function sync() {
        const values = rows.map(row => row.input.value.trim()).filter(Boolean);
        source.value = values.join(plans ? "\n" : ";");
        rows.forEach((row, index) => {
            row.number.textContent = String(index + 1).padStart(2, "0");
            row.input.setAttribute("aria-label", `${plans ? "Paid plan" : "Recipient email"} ${index + 1}`);
            row.remove.setAttribute("aria-label", `Remove ${plans ? "plan" : "recipient"} ${index + 1}`);
            row.remove.disabled = plans && rows.length === 1;
            row.input.setCustomValidity("");
        });
        if (source.value.length > 2000 && rows.length) {
            rows[rows.length - 1].input.setCustomValidity("This list is too long. Shorten or remove some entries.");
            feedback.textContent = "This list is too long. Shorten or remove some entries.";
        } else {
            feedback.textContent = !plans && rows.length === 0 ? "No recipients added. Upgrade requests will appear in the inbox only." : "";
        }
        addButton.disabled = plans && rows.length >= 20;
    }

    function addRow(value = "", focus = true) {
        if (plans && rows.length >= 20 && focus) return;
        const element = document.createElement("div");
        element.className = "configuration-list-row";
        element.setAttribute("role", "listitem");
        const number = document.createElement("span");
        number.className = "list-row-number";
        number.setAttribute("aria-hidden", "true");
        const input = document.createElement("input");
        input.type = plans ? "text" : "email";
        input.maxLength = plans ? 100 : 320;
        input.required = true;
        input.value = value;
        input.placeholder = plans ? "e.g. Business" : "e.g. accounts@company.com";
        const remove = document.createElement("button");
        remove.type = "button";
        remove.className = "list-remove";
        remove.textContent = "Remove";
        const row = { element, number, input, remove };
        rows.push(row);
        input.addEventListener("input", sync);
        remove.addEventListener("click", () => {
            if (plans && rows.length === 1) return;
            const index = rows.indexOf(row);
            rows.splice(index, 1);
            element.remove();
            sync();
            (rows[Math.min(index, rows.length - 1)]?.input || addButton).focus();
        });
        element.append(number, input, remove);
        list.append(element);
        sync();
        if (focus) input.focus();
    }

    const initial = source.value.split(plans ? /[\r\n]+/ : /[,;\r\n]+/).map(value => value.trim()).filter(Boolean);
    // Preserve every stored entry, including legacy lists longer than the current add limit.
    initial.forEach(value => addRow(value, false));
    if (plans && rows.length === 0) addRow("", false);
    source.hidden = true;
    source.required = false;
    list.hidden = false;
    addButton.hidden = false;
    addButton.addEventListener("click", () => addRow());
    sync();
});

document.querySelectorAll('[data-plan-catalog]').forEach(catalog=>{
    const cards=catalog.querySelector('[data-plan-cards]');
    const template=cards.querySelector('[data-plan-card]')?.cloneNode(true);
    const refresh=()=>{
        const rows=[...cards.querySelectorAll('[data-plan-card]')];
        rows.forEach((row,index)=>{
            row.querySelector('[data-plan-number]').textContent=index+1;
            row.querySelector('[data-remove-plan]').disabled=rows.length===1;
            row.querySelectorAll('input,textarea,select').forEach(field=>{
                field.name=field.name.replace(/PlanDetails\[\d+\]/,'PlanDetails['+index+']');
                const old=field.id;
                field.id=field.id.replace(/PlanDetails_\d+__/,'PlanDetails_'+index+'__');
                [...row.querySelectorAll('label')].filter(label=>label.htmlFor===old).forEach(label=>label.htmlFor=field.id);
            });
        });
        catalog.querySelector('[data-add-plan]').disabled=rows.length>=20;
    };
    catalog.addEventListener('click',event=>{
        const remove=event.target.closest('[data-remove-plan]');
        if(remove&&cards.children.length>1){remove.closest('[data-plan-card]').remove();refresh();}
        if(event.target.closest('[data-add-plan]')&&template&&cards.children.length<20){
            const row=template.cloneNode(true);
            row.querySelectorAll('input,textarea,select').forEach(field=>field.value='');
            cards.append(row);refresh();row.querySelector('input').focus();
        }
    });
    refresh();
});
