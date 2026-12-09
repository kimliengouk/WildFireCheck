/* WildFireCheck — tiny visitor beacon for the admin "Live visitors" view.
   Sends: page view, a ping every 30s while the tab is visible, and "leave".
   No cookies; a random visitor id is kept in localStorage. No IP is stored in the database. */
(function () {
    "use strict";
    if (navigator.webdriver) return;
    var vid;
    try {
        if (localStorage.getItem("wfc.noTrack") === "1") return; // site owner (set by the admin panel)
        vid = localStorage.getItem("wfc.vid");
        if (!vid) {
            vid = (window.crypto && crypto.randomUUID ? crypto.randomUUID().replace(/-/g, "") : (Math.random().toString(36).slice(2) + Date.now().toString(36)));
            localStorage.setItem("wfc.vid", vid);
        }
    } catch (e) {
        vid = Math.random().toString(36).slice(2) + Date.now().toString(36);
    }

    function place() {
        try { return JSON.parse(localStorage.getItem("wfc.loc")) || {}; } catch (e) { return {}; }
    }

    function send(type) {
        var l = place();
        var body = new URLSearchParams({
            v: vid,
            t: type,
            p: location.pathname,
            ti: (document.title || "").slice(0, 120),
            r: type === "view" ? document.referrer : "",
            z: l.zip || "",
            pl: l.label || ""
        });
        try {
            if (navigator.sendBeacon) navigator.sendBeacon("/Track.ashx", body);
            else fetch("/Track.ashx", { method: "POST", body: body, keepalive: true, credentials: "omit" });
        } catch (e) { }
    }

    window.wfcTrack = send;
    send("view");
    setInterval(function () { if (!document.hidden) send("ping"); }, 30000);
    document.addEventListener("visibilitychange", function () { if (!document.hidden) send("ping"); });
    window.addEventListener("pagehide", function () { send("leave"); });
})();
