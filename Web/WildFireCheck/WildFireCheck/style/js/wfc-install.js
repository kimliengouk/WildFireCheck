/* WildFireCheck — installation request form (installation-service.html#request)
   Submits to /InstallRequest.ashx without leaving the page. Works without JavaScript too (plain POST + redirect). */
(function () {
    "use strict";
    var form = document.getElementById("installForm");
    if (!form) return;
    var done = document.getElementById("installDone");
    var errBox = document.getElementById("installError");
    var started = Date.now();
    var params = new URLSearchParams(location.search);

    function field(n) { return form.elements[n]; }
    function setErr(name, msg) {
        var el = form.querySelector('.field-err[data-for="' + name + '"]');
        var input = field(name);
        if (el) el.textContent = msg || "";
        if (input && input.setAttribute) { if (msg) input.setAttribute("aria-invalid", "true"); else input.removeAttribute("aria-invalid"); }
    }
    function clearErrs() {
        form.querySelectorAll(".field-err").forEach(function (e) { e.textContent = ""; });
        form.querySelectorAll("[aria-invalid]").forEach(function (e) { e.removeAttribute("aria-invalid"); });
        errBox.textContent = "";
    }
    function showDone(msg) {
        form.hidden = true;
        done.hidden = false;
        if (msg) document.getElementById("installDoneMsg").textContent = msg;
        done.focus();
        done.scrollIntoView({ behavior: "smooth", block: "center" });
    }

    // Pre-fill: ZIP the visitor already checked on the map, and ?need= from links on other pages
    try {
        var loc = JSON.parse(localStorage.getItem("wfc.loc") || "null");
        if (loc && loc.zip && !field("zip").value) field("zip").value = loc.zip;
    } catch (e) { }
    var need = params.get("need");
    if (need && field("need").querySelector('option[value="' + need + '"]')) field("need").value = need;

    // Result of a no-JavaScript submit
    if (params.get("request") === "sent") showDone("Thanks! We received your request and will be in touch soon.");
    if (params.get("request") === "error") errBox.textContent = "We couldn't send your request. Please check the form or call 714-800-9246.";

    // Keep ZIP numeric; clear a field's error as the visitor fixes it
    field("zip").addEventListener("input", function (e) { e.target.value = e.target.value.replace(/\D/g, "").slice(0, 5); });
    form.addEventListener("input", function (e) { if (e.target.name) setErr(e.target.name, ""); });

    function validate() {
        var errs = {}, v = function (n) { return (field(n).value || "").trim(); };
        var contact = (form.querySelector('input[name="contact"]:checked') || {}).value || "phone";
        var digits = v("phone").replace(/\D/g, "");
        if (!v("name")) errs.name = "Please enter your name.";
        if (!/^\d{5}$/.test(v("zip"))) errs.zip = "Enter your 5-digit ZIP code.";
        if (!v("phone") && !v("email")) errs.phone = "Enter a phone number or an email so we can reach you.";
        if (v("phone") && (digits.length < 10 || digits.length > 15)) errs.phone = "Enter a valid phone number, including area code.";
        if (v("email") && !/^[^@\s]+@[^@\s]+\.[^@\s]{2,}$/.test(v("email"))) errs.email = "Enter a valid email address.";
        if ((contact === "phone" || contact === "text") && !v("phone") && !errs.phone) errs.phone = "Add a phone number, or choose Email below.";
        if (contact === "email" && !v("email") && !errs.email) errs.email = "Add an email, or choose Phone or Text below.";
        return errs;
    }

    form.addEventListener("submit", function (e) {
        e.preventDefault();
        clearErrs();
        var errs = validate();
        var keys = Object.keys(errs);
        if (keys.length) {
            keys.forEach(function (k) { setErr(k, errs[k]); });
            errBox.textContent = "Please check the highlighted fields.";
            var first = field(keys[0]); if (first && first.focus) first.focus();
            return;
        }
        field("ts").value = String(Date.now() - started);
        var btn = form.querySelector('button[type="submit"]');
        btn.disabled = true; btn.classList.add("is-loading"); btn.textContent = "Sending…";

        fetch(form.action, {
            method: "POST",
            headers: { "X-Requested-With": "fetch", "Accept": "application/json", "Content-Type": "application/x-www-form-urlencoded" },
            body: new URLSearchParams(new FormData(form)).toString()
        }).then(function (r) {
            return r.json().catch(function () { return { ok: false, message: "Unexpected response. Please call 714-800-9246." }; });
        }).then(function (res) {
            if (res.ok) {
                showDone(res.message);
                if (window.wfcTrack) window.wfcTrack("ping");
                return;
            }
            if (res.errors) Object.keys(res.errors).forEach(function (k) { setErr(k, res.errors[k]); });
            errBox.textContent = res.message || "Something went wrong. Please try again.";
        }).catch(function () {
            errBox.textContent = "Couldn't send. Check your connection, or call or text 714-800-9246.";
        }).then(function () {
            btn.disabled = false; btn.classList.remove("is-loading"); btn.textContent = "Request installation help";
        });
    });
})();
