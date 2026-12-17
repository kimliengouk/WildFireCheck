/* ==========================================================================
   WildFireCheck — admin dashboard
   Views: overview · live · wildfires · subscribers · requests · community · alerts · updates · admins · account
   Data: /Admin/AdminApi.ashx (JSON, cookie-authenticated)
   ========================================================================== */
(function () {
    "use strict";

    var API = "/Admin/AdminApi.ashx";
    try { localStorage.setItem("wfc.noTrack", "1"); } catch (e) { } // don't count the owner as a visitor

    var $ = function (id) { return document.getElementById(id); };
    var view = $("view");
    var current = null, refreshTimer = null;
    var tableState = {}; // per-view: { q, filter, sort, asc, page }
    var appMsgDraft = {}; // Overview → "Send a message to the app" (survives the 1-minute refresh)
    var cache = {};

    var VIEWS = {
        overview: { title: "Overview", every: 60000, load: loadOverview },
        live: { title: "Live visitors", every: 10000, load: loadLive },
        wildfires: { title: "Wildfires", every: 120000, load: loadWildfires },
        subscribers: { title: "Subscribers", every: 0, load: loadSubscribers },
        removed: { title: "Removal list", every: 0, load: loadRemoved, nav: "subscribers" },
        schedule: { title: "Reminder schedule", every: 0, load: loadSchedule },
        requests: { title: "Install requests", every: 60000, load: loadRequests },
        community: { title: "Community", every: 60000, load: loadCommunity },
        alerts: { title: "Alerts sent", every: 120000, load: loadAlerts },
        updates: { title: "Community updates", every: 120000, load: loadUpdates },
        admins: { title: "Admin users", every: 0, load: loadAdmins },
        settings: { title: "Settings", every: 0, load: loadSettings },
        group: { title: "Community group", every: 0, load: loadGroup, nav: "community" },
        account: { title: "My account", every: 0, load: loadAccount }
    };
    var IS_OWNER = document.body.getAttribute("data-owner") === "1";
    if (!IS_OWNER) { delete VIEWS.admins; delete VIEWS.settings; }
    var WIDE = { subscribers: 1, removed: 1, alerts: 1, group: 1 }; // views that use the full screen width
    var viewParam = null; // e.g. the group id in #group/12

    /* ---------------- utils ---------------- */
    function esc(s) {
        return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
            return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
        });
    }
    function num(n) { n = Number(n) || 0; return n.toLocaleString(); }
    function parseDate(s) { if (!s) return null; var d = new Date(String(s).replace(" ", "T")); return isNaN(d) ? null : d; }
    function fmtDate(s, withYear) {
        var d = parseDate(s); if (!d) return "—";
        return d.toLocaleString([], { month: "short", day: "numeric", year: withYear ? "numeric" : undefined, hour: "numeric", minute: "2-digit" });
    }
    function ago(sec) {
        sec = Math.max(0, Math.round(sec));
        if (sec < 60) return sec + "s";
        if (sec < 3600) return Math.floor(sec / 60) + "m " + (sec % 60) + "s";
        return Math.floor(sec / 3600) + "h " + Math.floor((sec % 3600) / 60) + "m";
    }
    function hoursSince(s) { var d = parseDate(s); return d ? (Date.now() - d.getTime()) / 3600000 : Infinity; }
    function blank(v) { return v == null || v === "" || String(v).toLowerCase() === "not available"; }
    function val(v) { return blank(v) ? '<span class="muted">—</span>' : esc(v); }
    function truthy(v) { return v === true || v === 1 || v === "1" || String(v).toLowerCase() === "true"; }

    var toastTimer;
    function toast(msg, isErr) {
        var t = $("toast");
        t.textContent = msg;
        t.className = "adm-toast show" + (isErr ? " err" : "");
        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () { t.className = "adm-toast"; }, 3500);
    }

    function api(action, opts) {
        opts = opts || {};
        var init = { credentials: "same-origin", headers: { "Accept": "application/json", "X-WFC-Admin": "1" } };
        if (opts.post) {
            init.method = "POST";
            init.headers["Content-Type"] = "application/x-www-form-urlencoded";
            init.body = new URLSearchParams(opts.post).toString();
        }
        var qs = opts.query ? "&" + new URLSearchParams(opts.query).toString() : "";
        return fetch(API + "?action=" + encodeURIComponent(action) + qs, init).then(function (r) {
            var ct = r.headers.get("content-type") || "";
            if (r.status === 401 || (r.redirected && /\/admin\/login\.aspx/i.test(r.url || ""))) {
                window.location.href = "/Admin/Login.aspx?ReturnUrl=%2fAdmin%2f";
                throw new Error("auth");
            }
            if (ct.indexOf("json") === -1) {
                // Not a sign-out: the server sent an error page (database down, timeout, ...). Show it, don't reload.
                return r.text().then(function (t) {
                    var m = /<title>([^<]*)<\/title>/i.exec(t || "");
                    var s = (m ? m[1] : String(t || "").replace(/<[^>]*>/g, " ")).replace(/\s+/g, " ").trim().slice(0, 200);
                    throw new Error("HTTP " + r.status + (s ? ": " + s : "") + " (the server didn't return data; if the database is down, use Test connection below)");
                });
            }
            return r.json().then(function (j) {
                if (!r.ok) throw new Error(j.error || ("HTTP " + r.status));
                return j;
            });
        });
    }

    function setUpdated() {
        $("updated").textContent = "Updated " + new Date().toLocaleTimeString([], { hour: "numeric", minute: "2-digit", second: "2-digit" });
    }
    function setRequestsBadge(n) {
        var b = $("navRequests"); if (!b) return;
        n = Number(n) || 0;
        b.textContent = n; b.hidden = n === 0;
        b.title = n + " new request" + (n === 1 ? "" : "s");
    }
    function setLive(n) {
        $("topLive").textContent = n; $("navLive").textContent = n;
    }

    /* ---------------- routing ---------------- */
    function go() {
        var parts = (location.hash || "#overview").slice(1).split("/");
        var name = parts[0];
        if (!VIEWS[name]) name = "overview";
        var param = parts.length > 1 ? decodeURIComponent(parts[1]) : null;
        if (current !== name || viewParam !== param) {
            current = name;
            viewParam = param;
            stopGroupLive();
            var navName = VIEWS[name].nav || name;
            document.querySelectorAll(".adm-nav a").forEach(function (a) { a.classList.toggle("is-active", a.getAttribute("data-view") === navName); });
            view.classList.toggle("is-wide", !!WIDE[name]);
            document.querySelectorAll('.adm-side-foot a[href="#account"]').forEach(function (a) { a.classList.toggle("is-active", name === "account"); });
            $("viewTitle").textContent = VIEWS[name].title;
            document.title = VIEWS[name].title + " | WildFireCheck admin";
            view.innerHTML = '<div class="loading-block"></div>';
            document.body.classList.remove("adm-nav-open");
        }
        refresh();
    }

    function refresh() {
        clearTimeout(refreshTimer);
        var v = VIEWS[current];
        var btn = $("btnRefresh"); btn.classList.add("is-loading");
        Promise.resolve(v.load()).catch(function (e) {
            if (e.message !== "auth") { view.innerHTML = '<div class="panel-card"><b>Couldn\'t load this view.</b><div class="sub">' + esc(e.message) + '</div></div>'; }
        }).then(function () {
            btn.classList.remove("is-loading");
            setUpdated();
            if (v.every && !document.hidden) refreshTimer = setTimeout(refresh, v.every);
        });
    }

    /* ---------------- generic table ---------------- */
    // cols: [{ key, label, html(row) -> string, cls, sort(row) -> value, nosort, hidden (hidden until chosen) }]
    // opts: { search, placeholder, sort, asc, filters, actions, empty, onColumns(visibleCols) }
    // Every table has a "Columns" menu: tick the columns to show and drag (or use ↑ ↓) to reorder them.
    // Headers can also be dragged. The choice is saved per table in this browser (localStorage, best effort).
    function colPrefKey(name) { return "wfc.adm.cols." + name; }
    function loadColPrefs(name) {
        try {
            var j = JSON.parse(localStorage.getItem(colPrefKey(name)) || "null");
            if (j && typeof j === "object") return { order: Array.isArray(j.order) ? j.order : [], hidden: Array.isArray(j.hidden) ? j.hidden : [] };
        } catch (e) { }
        return null;
    }
    function saveColPrefs(name, p) {
        try { if (p) localStorage.setItem(colPrefKey(name), JSON.stringify(p)); else localStorage.removeItem(colPrefKey(name)); } catch (e) { }
    }
    function colLabel(c) { return c.label || (c.key === "_act" ? "Action" : c.key); }

    function table(name, rows, cols, opts) {
        opts = opts || {};
        var st = tableState[name] || (tableState[name] = { q: "", filter: opts.filters ? opts.filters[0].key : "", sort: opts.sort || null, asc: !!opts.asc, page: 0, menuOpen: false });
        var PAGE = 50;
        var byKey = {}; cols.forEach(function (c) { byKey[c.key] = c; });
        var defaults = { order: cols.map(function (c) { return c.key; }), hidden: cols.filter(function (c) { return c.hidden; }).map(function (c) { return c.key; }) };
        var prefs = loadColPrefs(name) || { order: defaults.order.slice(), hidden: defaults.hidden.slice() };

        // Saved order first; columns added in a later version slot in at their default place
        function ordered() {
            var out = prefs.order.filter(function (k) { return byKey[k]; });
            defaults.order.forEach(function (k, i) {
                if (out.indexOf(k) > -1) return;
                var prev = defaults.order.slice(0, i).reverse().filter(function (p) { return out.indexOf(p) > -1; })[0];
                out.splice(prev ? out.indexOf(prev) + 1 : 0, 0, k);
                if (byKey[k].hidden && prefs.hidden.indexOf(k) === -1 && prefs.order.length) prefs.hidden.push(k);
            });
            return out.map(function (k) { return byKey[k]; });
        }
        function visible() {
            var v = ordered().filter(function (c) { return prefs.hidden.indexOf(c.key) === -1; });
            return v.length ? v : [ordered()[0]];
        }
        function isDefault() {
            return JSON.stringify(ordered().map(function (c) { return c.key; })) === JSON.stringify(defaults.order) &&
                JSON.stringify(prefs.hidden.slice().sort()) === JSON.stringify(defaults.hidden.slice().sort());
        }
        function commit() {
            prefs.order = ordered().map(function (c) { return c.key; });
            saveColPrefs(name, isDefault() ? null : prefs);
            draw(); drawMenu();
        }
        function move(key, toIndex) {
            var keys = ordered().map(function (c) { return c.key; });
            var from = keys.indexOf(key); if (from < 0) return;
            keys.splice(from, 1);
            keys.splice(Math.max(0, Math.min(keys.length, toIndex)), 0, key);
            prefs.order = keys; commit();
        }

        function filtered() {
            var q = st.q.trim().toLowerCase();
            var f = opts.filters ? opts.filters.filter(function (x) { return x.key === st.filter; })[0] : null;
            var out = rows.filter(function (r) {
                if (f && f.test && !f.test(r)) return false;
                if (!q) return true;
                return (opts.search || []).some(function (k) { return String(r[k] == null ? "" : r[k]).toLowerCase().indexOf(q) > -1; });
            });
            if (st.sort) {
                var c = byKey[st.sort];
                var get = c && c.sort ? c.sort : function (r) { return r[st.sort]; };
                out.sort(function (a, b) {
                    var x = get(a), y = get(b);
                    if (x == null) return 1; if (y == null) return -1;
                    var r = (typeof x === "number" && typeof y === "number") ? x - y : String(x).localeCompare(String(y), undefined, { numeric: true });
                    return st.asc ? r : -r;
                });
            }
            return out;
        }

        function draw() {
            var vis = visible();
            var list = filtered();
            var pages = Math.max(1, Math.ceil(list.length / PAGE));
            if (st.page >= pages) st.page = pages - 1;
            var slice = list.slice(st.page * PAGE, st.page * PAGE + PAGE);
            var head = vis.map(function (c) {
                var cls = (c.nosort ? "nosort" : "") + (st.sort === c.key ? " sorted" + (st.asc ? " asc" : "") : "");
                return '<th data-k="' + esc(c.key) + '" class="' + cls + (c.headCls ? " " + c.headCls : "") + '" draggable="true" title="' + (c.nosort ? "" : "Click to sort. ") + 'Drag to move this column">' + (c.headHtml ? c.headHtml() : esc(colLabel(c))) + "</th>";
            }).join("");
            var body = slice.length ? slice.map(function (r) {
                return "<tr>" + vis.map(function (c) { return '<td class="' + (c.cls || "") + '">' + (c.html ? c.html(r) : val(r[c.key])) + "</td>"; }).join("") + "</tr>";
            }).join("") : '<tr><td colspan="' + vis.length + '" class="empty">' + esc(opts.empty || "Nothing to show.") + "</td></tr>";
            wrap.querySelector("thead").innerHTML = "<tr>" + head + "</tr>";
            wrap.querySelector("tbody").innerHTML = body;
            countEl.textContent = list.length === rows.length ? num(rows.length) + " total" : num(list.length) + " of " + num(rows.length);
            pager.innerHTML = pages > 1 ? '<span>Page ' + (st.page + 1) + " of " + pages + '</span><button type="button" class="btn" data-p="-1"' + (st.page === 0 ? " disabled" : "") + '>Prev</button><button type="button" class="btn" data-p="1"' + (st.page >= pages - 1 ? " disabled" : "") + ">Next</button>" : "";
            colBtn.querySelector("b").textContent = vis.length + "/" + cols.length;
            if (opts.onColumns) opts.onColumns(vis, host);
        }

        function drawMenu() {
            var all = ordered();
            menu.innerHTML = '<div class="col-menu-head"><b>Show columns</b><span>Drag or use the arrows to reorder</span></div><ul>' +
                all.map(function (c, i) {
                    var on = prefs.hidden.indexOf(c.key) === -1;
                    return '<li draggable="true" data-k="' + esc(c.key) + '"><span class="grip" aria-hidden="true">⋮⋮</span>' +
                        '<label><input type="checkbox" data-col="' + esc(c.key) + '"' + (on ? " checked" : "") + "> " + esc(colLabel(c)) + "</label>" +
                        '<button type="button" class="mv" data-mv="-1" aria-label="Move ' + esc(colLabel(c)) + ' up"' + (i === 0 ? " disabled" : "") + ">↑</button>" +
                        '<button type="button" class="mv" data-mv="1" aria-label="Move ' + esc(colLabel(c)) + ' down"' + (i === all.length - 1 ? " disabled" : "") + ">↓</button></li>";
                }).join("") + '</ul><div class="col-menu-foot"><button type="button" class="link-btn" data-colall>Show all</button><button type="button" class="link-btn" data-colreset' + (isDefault() ? " disabled" : "") + ">Reset to default</button></div>";
        }
        function openMenu(open) {
            st.menuOpen = open;
            menu.hidden = !open;
            colBtn.setAttribute("aria-expanded", open ? "true" : "false");
            if (open) drawMenu();
        }

        var host = document.createElement("div");
        var filterHtml = opts.filters ? '<select class="input" aria-label="Filter">' + opts.filters.map(function (f) { return '<option value="' + f.key + '"' + (f.key === st.filter ? " selected" : "") + ">" + esc(f.label) + "</option>"; }).join("") + "</select>" : "";
        host.innerHTML = '<div class="toolbar"><input type="search" class="input" placeholder="' + esc(opts.placeholder || "Search…") + '" value="' + esc(st.q) + '" aria-label="Search">' + filterHtml +
            '<span class="count"></span><span class="spacer"></span>' + (opts.actions || "") +
            '<div class="col-pick"><button type="button" class="btn col-btn" aria-haspopup="true" aria-expanded="false" title="Choose and reorder columns">' +
            '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 4v16M15 4v16"/></svg>' +
            'Columns <b></b></button><div class="col-menu" role="dialog" aria-label="Choose columns" hidden></div></div>' +
            '</div><div class="table-wrap"><table class="dt"><thead></thead><tbody></tbody></table></div><div class="pager"></div>';
        var wrap = host.querySelector(".table-wrap"), countEl = host.querySelector(".count"), pager = host.querySelector(".pager");
        var colBtn = host.querySelector(".col-btn"), menu = host.querySelector(".col-menu");
        host.querySelector('input[type="search"]').addEventListener("input", function (e) { st.q = e.target.value; st.page = 0; draw(); });
        var sel = host.querySelector(".toolbar > select"); if (sel) sel.addEventListener("change", function (e) { st.filter = e.target.value; st.page = 0; draw(); });
        wrap.addEventListener("click", function (e) {
            var th = e.target.closest("th"); if (!th || th.classList.contains("nosort")) return;
            var k = th.getAttribute("data-k");
            if (st.sort === k) st.asc = !st.asc; else { st.sort = k; st.asc = false; }
            draw();
        });
        pager.addEventListener("click", function (e) { var b = e.target.closest("[data-p]"); if (!b) return; st.page += Number(b.getAttribute("data-p")); draw(); window.scrollTo({ top: 0 }); });

        // Columns menu
        colBtn.addEventListener("click", function () { openMenu(menu.hidden); });
        menu.addEventListener("change", function (e) {
            var cb = e.target.closest("[data-col]"); if (!cb) return;
            var k = cb.getAttribute("data-col");
            prefs.hidden = prefs.hidden.filter(function (x) { return x !== k; });
            if (!cb.checked) {
                if (visible().length <= 1 && visible()[0].key === k) { cb.checked = true; toast("Keep at least one column.", true); return; }
                prefs.hidden.push(k);
            }
            commit();
        });
        menu.addEventListener("click", function (e) {
            var mv = e.target.closest("[data-mv]");
            if (mv) {
                var k = mv.closest("li").getAttribute("data-k");
                var keys = ordered().map(function (c) { return c.key; });
                move(k, keys.indexOf(k) + Number(mv.getAttribute("data-mv")));
                var again = menu.querySelector('li[data-k="' + k + '"] [data-mv="' + mv.getAttribute("data-mv") + '"]');
                if (again && !again.disabled) again.focus(); else { var cb2 = menu.querySelector('li[data-k="' + k + '"] input'); if (cb2) cb2.focus(); }
                return;
            }
            if (e.target.closest("[data-colall]")) { prefs.hidden = []; commit(); return; }
            if (e.target.closest("[data-colreset]")) { prefs = { order: defaults.order.slice(), hidden: defaults.hidden.slice() }; commit(); }
        });

        // Drag and drop (menu rows and table headers share the same logic)
        var dragKey = null;
        function dragSetup(container, itemSel) {
            container.addEventListener("dragstart", function (e) {
                var it = e.target.closest && e.target.closest(itemSel); if (!it) return;
                dragKey = it.getAttribute("data-k");
                it.classList.add("is-dragging");
                try { e.dataTransfer.effectAllowed = "move"; e.dataTransfer.setData("text/plain", dragKey); } catch (x) { }
            });
            container.addEventListener("dragover", function (e) {
                if (!dragKey) return;
                var it = e.target.closest(itemSel); if (!it) return;
                e.preventDefault();
                var r = it.getBoundingClientRect();
                var after = it.tagName === "TH" ? e.clientX > r.left + r.width / 2 : e.clientY > r.top + r.height / 2;
                container.querySelectorAll(".drop-before,.drop-after").forEach(function (x) { if (x !== it) x.classList.remove("drop-before", "drop-after"); });
                it.classList.toggle("drop-after", after); it.classList.toggle("drop-before", !after);
            });
            container.addEventListener("drop", function (e) {
                if (!dragKey) return;
                var it = e.target.closest(itemSel); if (!it) return;
                e.preventDefault();
                var target = it.getAttribute("data-k"), after = it.classList.contains("drop-after");
                var keys = ordered().map(function (c) { return c.key; }).filter(function (k) { return k !== dragKey; });
                var idx = keys.indexOf(target) + (after ? 1 : 0);
                var k = dragKey; dragKey = null;
                if (target !== k) move(k, idx); else { draw(); drawMenu(); }
            });
            container.addEventListener("dragend", function () {
                dragKey = null;
                container.querySelectorAll(".is-dragging,.drop-before,.drop-after").forEach(function (x) { x.classList.remove("is-dragging", "drop-before", "drop-after"); });
            });
        }
        dragSetup(menu, "li[data-k]");
        dragSetup(wrap, "th[data-k]");

        draw();
        if (st.menuOpen) openMenu(true); // keep the menu open across an automatic refresh
        return host;
    }
    // Close an open Columns menu when clicking elsewhere or pressing Esc
    document.addEventListener("click", function (e) {
        document.querySelectorAll(".col-pick").forEach(function (p) {
            var m = p.querySelector(".col-menu");
            if (m && !m.hidden && !p.contains(e.target) && document.contains(e.target)) p.querySelector(".col-btn").click();
        });
    });
    document.addEventListener("keydown", function (e) {
        if (e.key !== "Escape") return;
        document.querySelectorAll(".col-pick").forEach(function (p) {
            var m = p.querySelector(".col-menu");
            if (m && !m.hidden) { p.querySelector(".col-btn").click(); p.querySelector(".col-btn").focus(); }
        });
    });

    // Chat photo, GIF or video (opens the full file in a new tab; videos play there)
    function cmMedia(id, type, imgAttrs) {
        if (!id) return "";
        var q = encodeURIComponent(id), label = type === "voice" ? "Voice message" : type === "video" ? "Video" : type === "gif" ? "GIF" : "Photo";
        if (type === "voice") return '<span class="tag neutral">🎤 Voice message</span><audio controls preload="none" src="/CommunityImage.ashx?s=f&id=' + q + '" style="display:block;height:34px;margin:4px 0 6px;max-width:260px"></audio>';
        return '<a href="/CommunityImage.ashx?s=f&id=' + q + '" target="_blank" rel="noopener" class="cm-media-link" title="Open ' + label.toLowerCase() + '">' +
            '<img src="/CommunityImage.ashx?s=t&id=' + q + '" alt="' + label + '" ' + imgAttrs + ">" +
            (type ? '<span class="tag neutral">' + (type === "video" ? "▶ Video" : "GIF") + "</span>" : "") + "</a>";
    }

    function mount(nodes) {
        var y = window.scrollY;
        view.innerHTML = "";
        nodes.forEach(function (n) { if (typeof n === "string") view.insertAdjacentHTML("beforeend", n); else view.appendChild(n); });
        window.scrollTo(0, y);
    }

    /* ---------------- overview ---------------- */
    function kpi(label, value, sub, cls) {
        return '<div class="kpi ' + (cls || "") + '"><div class="kpi-label">' + (cls === "is-live" ? '<span class="kpi-dot"></span>' : "") + esc(label) + '</div><div class="kpi-value">' + value + '</div><div class="kpi-sub">' + (sub || "&nbsp;") + "</div></div>";
    }
    function rank(list, emptyText, fmt) {
        if (!list || !list.length) return '<div class="empty">' + esc(emptyText) + "</div>";
        var max = Math.max.apply(null, list.map(function (x) { return Number(x.n) || 0; })) || 1;
        return '<ul class="rank">' + list.map(function (x) {
            return '<li><span class="name">' + (fmt ? fmt(x.name) : esc(x.name)) + '</span><span class="n">' + num(x.n) + '</span><span class="bar-bg"><span class="bar-fg" style="width:' + Math.max(3, (Number(x.n) / max) * 100) + '%"></span></span></li>';
        }).join("") + "</ul>";
    }

    function loadOverview() {
        return api("overview").then(function (d) {
            setLive(d.live);
            var days = d.visits || [];
            var today = days[days.length - 1] || { views: 0, visitors: 0 };
            var yest = days[days.length - 2] || { views: 0, visitors: 0 };
            var f = d.fires || {}, s = d.subscribers || {}, a = d.alerts || {}, q = d.requests || {};
            setRequestsBadge(q.newCount);
            var delta = today.visitors - yest.visitors;

            var kpis = '<div class="kpis">' +
                kpi("Live now", num(d.live), "active in the last 90 sec", "is-live") +
                kpi("Visitors today", num(today.visitors), num(today.views) + " page views · " + (delta >= 0 ? "+" : "") + delta + " vs yesterday") +
                kpi("Wildfires in database", num(f.total), num(f.last24h) + " discovered in last 24h") +
                kpi("Subscribers", num(s.total), num(s.verified) + " verified · " + num(s.last7d) + " new this week") +
                kpi("Alerts emailed", num(a.sent), num(a.sent7d) + " this week · " + num(a.pending) + " pending") +
                '<a href="#requests" class="kpi kpi-link">' + '<div class="kpi-label">Install requests</div><div class="kpi-value">' + num(q.newCount) + '</div><div class="kpi-sub">new · ' + num(q.total) + " total · " + num(q.last7d) + " this week</div></a>" +
                "</div>";

            var chartCard = document.createElement("div");
            chartCard.className = "panel-card";
            chartCard.innerHTML = "<h2>Page views per day</h2><div class=\"sub\">Last 14 days (Pacific time). Hover a bar for visitors.</div>" +
                (d.visitsError ? '<div class="note">Visitor stats unavailable: ' + esc(d.visitsError) + "</div>" : "") + '<div class="chart"></div>';
            barChart(chartCard.querySelector(".chart"), days);

            var zipCard = '<div class="panel-card"><h2>Most-checked ZIP codes</h2><div class="sub">Unique visitors, last 7 days</div>' +
                rank(d.topZips, "No ZIP searches yet.", function (z) { return '<a href="/?zip=' + esc(z) + '" target="_blank" rel="noopener">' + esc(z) + "</a>"; }) + "</div>";
            var row1 = document.createElement("div"); row1.className = "grid-2";
            row1.appendChild(chartCard); row1.insertAdjacentHTML("beforeend", zipCard);

            var recent = (d.recentAlerts || []).map(function (r) {
                return '<li><span class="name">' + esc(r.fire_name) + ' <span class="muted">→ ' + esc(r.email_address) + '</span></span><span class="n">' + (r.distance_miles != null ? Number(r.distance_miles).toFixed(1) + " mi" : "") + "</span></li>";
            }).join("");
            var row2 = '<div class="grid-3">' +
                '<div class="panel-card"><h2>Top referrers</h2><div class="sub">Where visitors came from, last 7 days</div>' + rank(d.topReferrers, "No referrals yet.") + "</div>" +
                '<div class="panel-card"><h2>Top pages</h2><div class="sub">Page views, last 7 days</div>' + rank(d.topPages, "No page views yet.") + "</div>" +
                '<div class="panel-card"><h2>Latest alert matches</h2><div class="sub">Most recent subscriber/fire matches</div>' + (recent ? '<ul class="rank">' + recent + "</ul>" : '<div class="empty">No alerts yet.</div>') + "</div>" +
                "</div>";
            var last = d.mailLast || "";
            var lastBad = /FAILED|rejected|Error/i.test(last);
            var mail = '<div class="panel-card" style="margin-top:14px"><div class="toolbar" style="margin:0"><div><h2>Email delivery</h2>' +
                '<div class="sub" style="margin:2px 0 0">Server ' + esc(d.mailHost || "") + (last ? ' · Last log entry: <span style="color:' + (lastBad ? "var(--danger)" : "var(--ink-2)") + '">' + esc(last) + "</span>" : " · No mail problems logged") + "</div></div>" +
                '<span class="spacer"></span><button type="button" class="btn btn-dark" id="btnTestMail">Send test email</button></div></div>' +
                '<div class="panel-card" style="margin-top:14px"><h2>Send a message to the app/web users</h2>' +
                '<div class="sub" style="margin:2px 0 12px">' + (d.pushEnabled ? 'Push is <b style="color:var(--safe)">on</b>. ' : 'Push is <b>off</b> (see Docs/MOBILE-SETUP.md), so messages only appear in the bell. ') +
                '<b>Phone app</b>: added to the person&rsquo;s bell in the iPhone/Android app (the red number goes up) and pops up as a notification. <b>Web</b>: sent as an email, tracked under Subscribers &rarr; History. Use it to test what people see.</div>' +
                '<form id="appMsgForm" class="app-msg" autocomplete="off">' +
                '<label class="field"><span class="field-label">Send to (email address)</span><input class="input" type="email" name="to" required maxlength="190" placeholder="name@example.com"></label>' +
                '<label class="field"><span class="field-label">Send through</span><select class="input" name="channel"><option value="app">Phone app (bell + notification)</option><option value="web">Web app (email)</option><option value="both">Both</option></select></label>' +
                '<label class="field"><span class="field-label">Title</span><input class="input" type="text" name="title" maxlength="100" placeholder="WildFireCheck"></label>' +
                '<label class="field app-msg-body"><span class="field-label">Message <span class="muted" id="appMsgCount">0/600</span></span><textarea class="input" name="message" rows="3" maxlength="600" required placeholder="Test: this is how a message from WildFireCheck looks on your phone."></textarea></label>' +
                '<div class="app-msg-foot"><button type="submit" class="btn btn-dark">Send message</button><span class="form-msg" id="appMsgResult" role="status"></span></div>' +
                "</form></div>";
            mount([kpis, row1, row2, mail]);
            barChart(view.querySelector(".chart"), days); // draw at final width
            // Message form: keep what was typed when the overview refreshes every minute
            var mf = $("appMsgForm");
            ["to", "title", "message", "channel"].forEach(function (k) { if (appMsgDraft[k]) mf.elements[k].value = appMsgDraft[k]; });
            if (!appMsgDraft.to) try { mf.elements.to.value = localStorage.getItem("wfc.adm.msgTo") || ""; } catch (x) { }
            if (appMsgDraft.result) { $("appMsgResult").className = appMsgDraft.resultCls; $("appMsgResult").textContent = appMsgDraft.result; }
            var countMsg = function () { $("appMsgCount").textContent = mf.elements.message.value.length + "/600"; };
            countMsg();
            var keepDraft = function () { ["to", "title", "message", "channel"].forEach(function (k) { appMsgDraft[k] = mf.elements[k].value; }); countMsg(); };
            mf.addEventListener("input", keepDraft);
            mf.addEventListener("change", keepDraft);
            mf.addEventListener("submit", function (e) {
                e.preventDefault();
                var b = mf.querySelector("button"), out = $("appMsgResult");
                var post = { to: mf.elements.to.value.trim(), title: mf.elements.title.value.trim(), message: mf.elements.message.value.trim(), channel: mf.elements.channel.value };
                b.disabled = true; b.textContent = "Sending…"; out.className = "form-msg"; out.textContent = "";
                api("sendAppMessage", { post: post }).then(function (res) {
                    var fully = post.channel === "web" ? res.emailed : post.channel === "both" ? (res.pushed && res.emailed) : res.pushed;
                    out.className = "form-msg " + (res.ok ? (fully ? "is-ok" : "is-warn") : "is-err");
                    out.textContent = res.message;
                    appMsgDraft.result = res.message; appMsgDraft.resultCls = out.className;
                    if (res.ok) {
                        try { localStorage.setItem("wfc.adm.msgTo", post.to); } catch (x) { }
                        mf.elements.message.value = ""; appMsgDraft.message = ""; countMsg();
                        toast(fully ? "Message sent." : "Sent, with a warning (see below).", !fully);
                    }
                }).catch(function (err) { out.className = "form-msg is-err"; out.textContent = err.message; })
                  .then(function () { b.disabled = false; b.textContent = "Send message"; });
            });
            $("btnTestMail").addEventListener("click", function (e) {
                var to = window.prompt("Send a test email to:", "info@wildfirecheck.com");
                if (!to) return;
                var b = e.currentTarget; b.disabled = true; b.textContent = "Sending…";
                api("testEmail", { post: { to: to } }).then(function (res) { toast(res.message, !res.ok); if (!res.ok) window.alert(res.message); })
                    .catch(function (err) { toast(err.message, true); })
                    .then(function () { b.disabled = false; b.textContent = "Send test email"; });
            });
        });
    }

    // Single-series bar chart: one hue, rounded data-end, 2px gap, hover tooltip, no legend.
    function barChart(el, days) {
        if (!el) return;
        var W = Math.max(280, el.clientWidth || 600), H = 220, padL = 34, padB = 26, padT = 10;
        var max = Math.max(4, Math.max.apply(null, days.map(function (d) { return d.views; })));
        var step = Math.pow(10, Math.floor(Math.log10(max))) || 1;
        var nice = Math.ceil(max / step) * step; if (nice / step < 3) { step = step / 2; nice = Math.ceil(max / step) * step; }
        var plotW = W - padL, plotH = H - padB - padT, n = days.length || 1, band = plotW / n, bw = Math.max(4, band - 2 - Math.min(10, band * .25));
        var y = function (v) { return padT + plotH - (v / nice) * plotH; };
        var svg = '<svg viewBox="0 0 ' + W + " " + H + '" role="img" aria-label="Page views per day, last 14 days">';
        svg += '<g class="grid">';
        for (var t = 0; t <= nice; t += step) svg += '<line x1="' + padL + '" x2="' + W + '" y1="' + y(t) + '" y2="' + y(t) + '"/>';
        svg += '</g><g class="axis">';
        for (t = 0; t <= nice; t += step) svg += '<text x="' + (padL - 8) + '" y="' + (y(t) + 4) + '" text-anchor="end">' + num(t) + "</text>";
        days.forEach(function (d, i) { if (i % 2 === (n - 1) % 2) svg += '<text x="' + (padL + band * i + band / 2) + '" y="' + (H - 6) + '" text-anchor="middle">' + esc(d.label) + "</text>"; });
        svg += "</g>";
        days.forEach(function (d, i) {
            var x = padL + band * i + (band - bw) / 2, top = y(d.views), h = Math.max(0, padT + plotH - top), r = Math.min(4, h, bw / 2);
            svg += '<rect class="hit" data-i="' + i + '" x="' + (padL + band * i) + '" y="' + padT + '" width="' + band + '" height="' + plotH + '"/>';
            if (h > 0) svg += '<path class="bar' + (i === n - 1 ? " is-today" : "") + '" data-i="' + i + '" d="M' + x + "," + (top + h) + " V" + (top + r) + " Q" + x + "," + top + " " + (x + r) + "," + top + " H" + (x + bw - r) + " Q" + (x + bw) + "," + top + " " + (x + bw) + "," + (top + r) + " V" + (top + h) + ' Z"/>';
        });
        svg += "</svg>";
        el.innerHTML = svg + '<div class="chart-tip"></div>' +
            '<table class="sr-only"><caption>Page views per day</caption><tr><th>Day</th><th>Views</th><th>Visitors</th></tr>' +
            days.map(function (d) { return "<tr><td>" + esc(d.label) + "</td><td>" + d.views + "</td><td>" + d.visitors + "</td></tr>"; }).join("") + "</table>";
        var tip = el.querySelector(".chart-tip");
        el.querySelectorAll(".hit").forEach(function (hit) {
            hit.addEventListener("mouseenter", function () {
                var i = +hit.getAttribute("data-i"), d = days[i];
                el.querySelectorAll(".bar").forEach(function (b) { b.classList.toggle("is-hover", +b.getAttribute("data-i") === i); });
                tip.innerHTML = esc(d.label) + "<br><b>" + num(d.views) + "</b> views · <b>" + num(d.visitors) + "</b> visitors";
                var sx = el.clientWidth / W;
                tip.style.left = ((padL + band * i + band / 2) * sx) + "px";
                tip.style.top = (Math.max(padT, y(d.views)) * sx - 6) + "px";
                tip.classList.add("show");
            });
        });
        el.querySelector("svg").addEventListener("mouseleave", function () { tip.classList.remove("show"); el.querySelectorAll(".bar").forEach(function (b) { b.classList.remove("is-hover"); }); });
    }

    /* ---------------- live ---------------- */
    var ICON = {
        Mobile: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="7" y="2" width="10" height="20" rx="2"/><path d="M11 18h2"/></svg>',
        Tablet: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="4" y="2" width="16" height="20" rx="2"/><path d="M11 18h2"/></svg>',
        Desktop: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><rect x="2" y="4" width="20" height="13" rx="2"/><path d="M8 21h8M12 17v4"/></svg>'
    };
    function loadLive() {
        return api("live").then(function (d) {
            setLive(d.count);
            var vs = d.visitors || [];
            var devices = {}; vs.forEach(function (v) { devices[v.Device] = (devices[v.Device] || 0) + 1; });
            var places = {}; vs.forEach(function (v) { if (v.Place || v.Zip) { var k = (v.Place || "") + (v.Zip ? " " + v.Zip : ""); places[k] = (places[k] || 0) + 1; } });
            var topPlaces = Object.keys(places).map(function (k) { return { name: k.trim(), n: places[k] }; }).sort(function (a, b) { return b.n - a.n; }).slice(0, 6);

            var kpis = '<div class="kpis">' +
                kpi("Live now", num(d.count), "active in the last " + d.windowSeconds + " sec", "is-live") +
                kpi("Mobile", num(devices.Mobile || 0), "") + kpi("Desktop", num(devices.Desktop || 0), "") + kpi("Tablet", num(devices.Tablet || 0), "") +
                "</div>";
            var list = vs.length ? '<div class="live-list">' + vs.map(function (v) {
                var where = v.Place || v.Zip ? esc((v.Place || "") + (v.Zip ? " " + v.Zip : "")) : '<span class="muted">no area checked yet</span>';
                return '<div class="live-item"><div class="live-ava">' + (ICON[v.Device] || ICON.Desktop) + '</div>' +
                    '<div class="live-main"><b>' + esc(v.Title || v.Page || "/") + '</b><span>' + esc(v.Page || "/") + " · Checking: " + where + "</span></div>" +
                    '<div class="live-meta"><span class="tag ok">' + (v.lastSeenSeconds < 40 ? "Active" : "Idle " + ago(v.lastSeenSeconds)) + "</span><br>" +
                    "On site " + ago(v.onSiteSeconds) + " · " + num(v.PageViews) + " page" + (v.PageViews === 1 ? "" : "s") + "<br>" +
                    esc(v.Device) + " · " + esc(v.Browser) + (v.Referrer ? " · from " + esc(v.Referrer) : "") + (v.Ip ? " · " + esc(v.Ip) : "") + "</div></div>";
            }).join("") + "</div>" : '<div class="panel-card"><div class="empty">Nobody is on the site right now. This page refreshes every 10 seconds.</div></div>';
            var side = '<div class="panel-card"><h2>Areas being checked</h2><div class="sub">Right now</div>' + rank(topPlaces, "No areas yet.") +
                '<p class="sub" style="margin:14px 0 0">Live data is kept in memory and resets when the site restarts. Bots are excluded. Your own visits aren\'t counted on this browser.</p></div>';
            var grid = '<div class="grid-2"><div>' + list + "</div>" + side + "</div>";
            mount([kpis, grid]);
        });
    }

    /* ---------------- wildfires ---------------- */
    function loadWildfires() {
        return api("wildfires").then(function (rows) {
            cache.wildfires = rows;
            var actions = '<button type="button" class="btn btn-dark" id="btnFireRefresh">Refresh fire data now</button>';
            var t = table("wildfires", rows, [
                { key: "fire_name", label: "Fire", html: function (r) { return "<b>" + esc(r.fire_name) + "</b>" + (hoursSince(r.discovery_time) < 24 ? ' <span class="tag new">New</span>' : "") + (r.status ? '<div class="muted">' + esc(r.status) + "</div>" : ""); } },
                { key: "discovery_time", label: "Discovered", cls: "nowrap", html: function (r) { return fmtDate(r.discovery_time, true); } },
                { key: "zipcode", label: "ZIP", cls: "nowrap" },
                { key: "area_acres_burned", label: "Acres", cls: "num", sort: function (r) { var n = parseFloat(r.area_acres_burned); return isNaN(n) ? null : n; }, html: function (r) { var n = parseFloat(r.area_acres_burned); return isNaN(n) ? val(null) : num(Math.round(n)); } },
                { key: "percent_contained", label: "Contained", cls: "num", sort: function (r) { var n = parseFloat(r.percent_contained); return isNaN(n) ? null : n; } },
                { key: "wind_speed", label: "Wind", cls: "nowrap", html: function (r) { return blank(r.wind_speed) ? val(r.wind_direction) : Math.round(r.wind_speed) + " mph " + esc(r.wind_direction || ""); } },
                { key: "comments", label: "Updates", cls: "num" },
                { key: "alerts_sent", label: "Alerts", cls: "num" },
                { key: "map", label: "Map", nosort: true, html: function (r) { return r.latitude != null ? '<a href="https://www.google.com/maps?q=' + encodeURIComponent(r.latitude + "," + r.longitude) + '" target="_blank" rel="noopener">Open ↗</a>' : ""; } }
            ], {
                search: ["fire_name", "zipcode", "status"], placeholder: "Search fire name or ZIP…", sort: "discovery_time",
                filters: [
                    { key: "all", label: "All fires" },
                    { key: "24h", label: "Discovered last 24h", test: function (r) { return hoursSince(r.discovery_time) < 24; } },
                    { key: "7d", label: "Discovered last 7 days", test: function (r) { return hoursSince(r.discovery_time) < 168; } },
                    { key: "alerts", label: "Triggered alerts", test: function (r) { return Number(r.alerts_sent) > 0; } }
                ],
                actions: actions, empty: "No wildfires in the database."
            });
            mount([t]);
            $("btnFireRefresh").addEventListener("click", function (e) {
                var b = e.currentTarget; b.disabled = true; b.textContent = "Refreshing…";
                api("refreshFires", { post: {} }).then(function (res) { toast(res.message, !res.ok); if (res.ok) loadWildfires(); })
                    .catch(function (err) { toast(err.message, true); })
                    .then(function () { b.disabled = false; b.textContent = "Refresh fire data now"; });
            });
        });
    }

    /* ---------------- subscribers ---------------- */
    function loadSubscribers() {
        return api("subscribers").then(function (rows) {
            cache.subscribers = rows;
            var eligible = rows.filter(remindEligible).length;
            var actions = '<button type="button" class="btn btn-dark" id="btnRemindAll"' + (eligible ? "" : " disabled") + ' title="Email a verification reminder to every pending subscriber who can be reminded now">' +
                'Send all reminders (' + eligible + ')</button>' +
                (IS_OWNER ? '<button type="button" class="btn" id="btnPolicy" title="Email all subscribers about a privacy policy update">Email policy update</button>' : "") +
                '<button type="button" class="btn" id="btnRules" title="Move pending sign-ups to Unconfirmed after the reminders, and delete them later">Rules</button>' +
                '<a class="btn" href="#removed" title="Subscribers who were removed or unsubscribed">Removal list</a>' +
                '<a class="btn" id="btnSubCsv" href="' + API + '?action=subscribers&amp;format=csv" title="Downloads the columns that are shown">Export CSV</a>';
            // Selection survives redraws (sort, filter, page); only pending / Unconfirmed rows can be selected
            var alive = {}; rows.forEach(function (r) { alive[r.email_address] = 1; });
            Object.keys(subSel).forEach(function (k) { if (!alive[k]) delete subSel[k]; });
            var t = table("subscribers", rows, [
                { key: "_sel", label: "Select", nosort: true, cls: "sel-col", headCls: "sel-col",
                  headHtml: function () { return '<input type="checkbox" class="sel-all" aria-label="Select all pending on this page" title="Select all pending on this page">'; },
                  html: function (r) {
                    if (truthy(r.confirm_email)) return "";
                    return '<input type="checkbox" class="row-sel" data-sel="' + esc(r.email_address) + '" aria-label="Select ' + esc(r.email_address) + '"' + (subSel[r.email_address] ? " checked" : "") + ">";
                } },
                { key: "email_address", label: "Email", html: function (r) { return '<button type="button" class="link-btn" data-detail="' + esc(r.email_address) + '" title="Show details">' + esc(r.email_address) + "</button>"; } },
                { key: "home_address", label: "Home address", cls: "wrap", hidden: true, html: function (r) { return val(r.home_address || r.update_home_address); } },
                { key: "zipcode", label: "ZIP", cls: "nowrap" },
                { key: "alert_radius", label: "Radius", cls: "num", sort: function (r) { return Number(r.alert_radius) || 10; }, html: function (r) {
                    return esc(Number(r.alert_radius) || 10) + " mi";
                } },
                { key: "latitude", label: "Lat / Long", cls: "nowrap", sort: function (r) { return Number(r.latitude) || null; }, html: function (r) {
                    var la = Number(r.latitude), lo = Number(r.longitude);
                    if (!la && !lo) return '<span class="muted" title="No location yet: no alerts until it has one">—</span>';
                    var src = r.location_source === "gps" ? "Current location" : r.location_source === "zip" ? "ZIP centre" : "Street address";
                    return '<a href="https://www.google.com/maps?q=' + la.toFixed(5) + "," + lo.toFixed(5) + '" target="_blank" rel="noopener" title="Open in Google Maps">' +
                        la.toFixed(4) + ", " + lo.toFixed(4) + '</a><div class="muted">' + esc(src) + "</div>";
                } },
                { key: "confirm_email", label: "Status", cls: "nowrap", sort: function (r) { return truthy(r.confirm_email) ? 2 : r.unconfirmed ? 0 : 1; }, html: function (r) {
                    if (truthy(r.confirm_email)) return '<span class="tag ok">Verified</span>';
                    if (r.unconfirmed) return '<span class="tag bad" title="Never confirmed after ' + esc(Number(r.reminder_count) || 0) + ' reminders. No more reminders are sent.">Unconfirmed</span>' +
                        '<div class="muted">Since ' + esc(dayYear(r.unconfirmed_at)) + (r.delete_on ? " · deleted " + esc(dayYear(r.delete_on)) : "") + "</div>";
                    var n = Number(r.reminder_count) || 0;
                    var d = parseDate(r.reminder_sent_at + "Z");
                    return '<span class="tag wait">Pending</span>' + (n ? '<div class="muted" title="Last reminder ' + esc(fmtDate(r.reminder_sent_at + "Z", true)) + '">Reminded ' + n + "× · " + (d ? d.toLocaleDateString([], { month: "short", day: "numeric" }) : "") + "</div>" : "");
                } },
                { key: "date_subscribe", label: "Subscribed", cls: "nowrap", html: function (r) { return fmtDate(r.date_subscribe, true); } },
                { key: "alerts_sent", label: "Alerts", cls: "num" },
                { key: "last_sent_at", label: "Last email", cls: "nowrap", sort: function (r) { return r.last_sent_at || null; }, html: function (r) {
                    if (!r.last_sent_at) return '<span class="muted" title="No email recorded since tracking started">—</span>';
                    return '<span title="' + esc(r.last_subject || "") + '">' + esc(KIND[r.last_kind] || r.last_kind || "Email") + '</span><div class="muted">' + esc(fmtDate(r.last_sent_at + "Z", true)) + "</div>";
                } },
                { key: "last_status", label: "Delivery", cls: "nowrap", sort: function (r) { return r.last_status || null; }, html: function (r) {
                    if (r.last_status === "sent") return '<span class="tag ok" title="Accepted by your mail server">Sent</span>';
                    if (r.last_status === "failed") return '<span class="tag bad" title="' + esc(r.last_error || "The mail server refused this email") + '">Failed</span>' + (r.last_error ? '<div class="muted err-line">' + esc(String(r.last_error).slice(0, 80)) + "</div>" : "");
                    if (r.last_status === "sending") return '<span class="tag neutral">Sending…</span>';
                    return '<span class="muted">—</span>';
                } },
                { key: "last_opened_at", label: "Opened", cls: "nowrap", sort: function (r) { return r.last_opened_at || (r.last_status === "sent" ? "" : null); }, html: function (r) {
                    if (r.last_status !== "sent") return '<span class="muted">—</span>';
                    if (r.last_opened_at) return '<span class="tag ok" title="First opened ' + esc(fmtDate(r.last_opened_at + "Z", true)) + '">Opened' + (Number(r.last_open_count) > 1 ? " " + num(r.last_open_count) + "×" : "") + '</span><div class="muted">' + esc(fmtDate(r.last_opened_at + "Z")) + "</div>";
                    return hoursSince(r.last_sent_at + "Z") > 48
                        ? '<span class="tag wait" title="Not opened after 2 days. It may be in Spam, unread, or the mail app blocks images.">Not opened</span>'
                        : '<span class="muted" title="Sent less than 2 days ago">Not yet</span>';
                } },
                { key: "last_clicked_at", label: "Clicked", cls: "nowrap", sort: function (r) { return r.last_clicked_at || (r.last_status === "sent" ? "" : null); }, html: function (r) {
                    if (r.last_status !== "sent") return '<span class="muted">—</span>';
                    if (r.last_clicked_at) return '<span class="tag ok">Clicked' + (Number(r.last_click_count) > 1 ? " " + num(r.last_click_count) + "×" : "") + '</span><div class="muted">' + esc(fmtDate(r.last_clicked_at + "Z")) + "</div>";
                    return '<span class="muted">No</span>';
                } },
                { key: "emails_sent", label: "All emails", cls: "nowrap", hidden: true, sort: function (r) { return Number(r.emails_sent) || 0; }, html: function (r) {
                    if (!Number(r.emails_sent) && !Number(r.emails_failed)) return '<span class="muted">—</span>';
                    return num(r.emails_sent) + " sent · " + num(r.emails_opened) + " opened · " + num(r.emails_clicked) + " clicked" + (Number(r.emails_failed) ? '<div class="muted err-line">' + num(r.emails_failed) + " failed</div>" : "");
                } },
                { key: "_act", label: "Action", nosort: true, cls: "nowrap", html: function (r) {
                    var remind = "";
                    if (!truthy(r.confirm_email)) {
                        var recent = r.reminder_sent_at && hoursSince(r.reminder_sent_at + "Z") < 24;
                        remind = '<button type="button" class="icon-btn neutral" data-remind="' + esc(r.email_address) + '"' + (recent ? ' disabled title="Already reminded in the last 24 hours"' : ' title="Email the verification link again"') + ">" +
                            (recent ? "Reminded" : "Send reminder") + "</button> ";
                    }
                    return remind + '<button type="button" class="icon-btn neutral" data-hist="' + esc(r.email_address) + '" title="Every email sent to this subscriber">History</button> ' +
                        '<button type="button" class="icon-btn" data-del="' + esc(r.email_address) + '">Remove</button>';
                } }
            ], {
                search: ["email_address", "home_address", "update_home_address", "zipcode"], placeholder: "Search email, address or ZIP…", sort: "date_subscribe",
                filters: [
                    { key: "all", label: "All subscribers" },
                    { key: "verified", label: "Verified", test: function (r) { return truthy(r.confirm_email); } },
                    { key: "pending", label: "Pending verification", test: function (r) { return !truthy(r.confirm_email) && !r.unconfirmed; } },
                    { key: "unconfirmed", label: "Unconfirmed", test: function (r) { return !!r.unconfirmed; } },
                    { key: "notopened", label: "Last email not opened", test: function (r) { return r.last_status === "sent" && !r.last_opened_at && hoursSince(r.last_sent_at + "Z") > 48; } },
                    { key: "neveropened", label: "Never opened any email", test: function (r) { return Number(r.emails_sent) > 0 && !Number(r.emails_opened); } },
                    { key: "opened", label: "Opened last email", test: function (r) { return r.last_status === "sent" && !!r.last_opened_at; } },
                    { key: "clicked", label: "Clicked a link", test: function (r) { return Number(r.emails_clicked) > 0; } },
                    { key: "failed", label: "Last email failed", test: function (r) { return r.last_status === "failed"; } }
                ],
                actions: actions, empty: "No subscribers yet.",
                onColumns: function (vis, host) {
                    syncSel(host);
                    var a = host.querySelector("#btnSubCsv"); if (!a) return;
                    var keys = [];
                    vis.forEach(function (c) { (CSV_FOR[c.key] || []).forEach(function (k) { if (keys.indexOf(k) === -1) keys.push(k); }); });
                    a.href = API + "?action=subscribers&format=csv" + (keys.length ? "&cols=" + encodeURIComponent(keys.join(",")) : "");
                }
            });
            var note = '<p class="adm-hint"><b>Email tracking:</b> <i>Sent</i> means your mail server accepted the email. <i>Opened</i> is an estimate: some mail apps block images (no open is recorded), and Apple Mail opens emails automatically. <i>Clicked</i> is reliable. No sender can see whether an email went to Spam; <i>Not opened</i> after 2 days is the best hint.</p>';
            t.addEventListener("change", function (e) {
                if (e.target.classList.contains("row-sel")) {
                    var em = e.target.getAttribute("data-sel");
                    if (e.target.checked) subSel[em] = 1; else delete subSel[em];
                    syncSel(t);
                } else if (e.target.classList.contains("sel-all")) {
                    var on = e.target.checked;
                    t.querySelectorAll(".row-sel").forEach(function (cb) {
                        cb.checked = on;
                        if (on) subSel[cb.getAttribute("data-sel")] = 1; else delete subSel[cb.getAttribute("data-sel")];
                    });
                    syncSel(t);
                }
            });
            t.addEventListener("click", function (e) {
                var mv = e.target.closest("[data-bulk]");
                if (mv) {
                    var act = mv.getAttribute("data-bulk"), picked = Object.keys(subSel);
                    if (act === "clear") { subSel = {}; t.querySelectorAll(".row-sel").forEach(function (cb) { cb.checked = false; }); syncSel(t); return; }
                    var toUnc = act === "unconfirmed";
                    if (!window.confirm(toUnc
                        ? "Move " + picked.length + " selected subscriber" + (picked.length === 1 ? "" : "s") + " to Unconfirmed?\n\nThey get no more reminders and are deleted " + ruleMonthsText() + " from today, unless they confirm or sign up again first. Verified subscribers are skipped."
                        : "Move " + picked.length + " selected subscriber" + (picked.length === 1 ? "" : "s") + " back to Pending?\n\nTheir reminder count starts again from 0.")) return;
                    mv.disabled = true;
                    api("moveUnconfirmed", { post: { emails: picked.join("\n"), to: toUnc ? "unconfirmed" : "pending" } }).then(function (res) {
                        toast(res.message, !res.ok);
                        subSel = {};
                        loadSubscribers();
                    }).catch(function (err) { toast(err.message, true); mv.disabled = false; });
                    return;
                }
                var rb = e.target.closest("[data-remind]");
                if (rb) {
                    var em = rb.getAttribute("data-remind");
                    if (!window.confirm("Email " + em + " a reminder with their verification link?")) return;
                    rb.disabled = true; rb.textContent = "Sending…";
                    api("remindSubscriber", { post: { email: em } }).then(function (res) {
                        toast(res.message, !res.ok);
                        if (res.ok) loadSubscribers(); else { rb.disabled = false; rb.textContent = "Send reminder"; }
                    }).catch(function (err) { toast(err.message, true); rb.disabled = false; rb.textContent = "Send reminder"; });
                    return;
                }
                var hb = e.target.closest("[data-hist]");
                if (hb) { showEmailHistory(hb.getAttribute("data-hist")); return; }
                var db = e.target.closest("[data-detail]");
                if (db) { showSubscriber(db.getAttribute("data-detail")); return; }
                if (e.target.closest("#btnPolicy")) { showPolicyDialog(); return; }
                if (e.target.closest("#btnRules")) { showRulesDialog(); return; }
                if (e.target.closest("#btnRemindAll")) {
                    var nn = rows.filter(remindEligible).length;
                    if (!window.confirm("Send a verification reminder to all " + nn + " pending subscriber" + (nn === 1 ? "" : "s") + " now?\n\n" +
                        "Skips anyone reminded in the last 7 days, anyone already reminded 3 times, and sign-ups older than a year. " +
                        "Sends one every 3 seconds in the background (about " + Math.max(1, Math.ceil(nn * 3 / 60)) + " min); you can leave this page.")) return;
                    var ab = $("btnRemindAll"); ab.disabled = true;
                    api("remindAllPending", { post: {} }).then(function (res) {
                        toast(res.message, !res.ok);
                        if (res.ok) watchReminders(); else ab.disabled = false;
                    }).catch(function (err) { toast(err.message, true); ab.disabled = false; });
                    return;
                }
                var b = e.target.closest("[data-del]");
                if (b) { confirmRemove(b.getAttribute("data-del")); return; }
                // Click anywhere else on a row: details
                var tr = e.target.closest("tbody tr");
                if (tr && !e.target.closest("a,button,input,select,label,.sel-col")) {
                    var dbtn = tr.querySelector("[data-detail]");
                    if (dbtn) showSubscriber(dbtn.getAttribute("data-detail"));
                }
            });
            var bulk = '<div class="bulk-bar" id="subBulk" hidden><b id="subBulkN"></b>' +
                '<button type="button" class="btn btn-dark" data-bulk="unconfirmed">Move to Unconfirmed</button>' +
                '<button type="button" class="btn" data-bulk="pending">Move back to Pending</button>' +
                '<button type="button" class="link-btn" data-bulk="clear">Clear selection</button></div>';
            t.querySelector(".toolbar").insertAdjacentHTML("afterend", bulk);
            syncSel(t);
            mount(['<div class="remind-progress" id="remindProgress" hidden></div><div class="remind-progress" id="policyProgress" hidden></div>', t, note]);
            api("subrules").then(function (d) { ruleMonths = d.deleteMonths; }).catch(function () { });
            api("reminderstatus").then(function (st) { if (st.running || (st.finishedAgoSec >= 0 && st.finishedAgoSec < 300)) watchReminders(); }).catch(function () { });
            if (IS_OWNER) api("policystatus").then(function (st) { if (st.job && (st.job.running || (st.job.finishedAgoSec >= 0 && st.job.finishedAgoSec < 300))) watchPolicy(); }).catch(function () { });
        });
    }
    var KIND = { verify: "Verification", reminder: "Reminder", alert: "Wildfire alert", install: "Install request", message: "Admin message", removed: "Removal notice", policy: "Policy update", other: "Email" };

    /* ---------------- subscriber dialogs ---------------- */
    function adminDialog(id, title, sub, body) {
        var dlg = document.getElementById(id);
        if (!dlg) {
            dlg = document.createElement("dialog");
            dlg.id = id; dlg.className = "adm-dialog";
            document.body.appendChild(dlg);
            dlg.addEventListener("click", function (e) { if (e.target === dlg || e.target.closest("[data-close]")) dlg.close(); });
        }
        dlg.innerHTML = '<div class="adm-dialog-in"><div class="adm-dialog-head"><div><b>' + esc(title) + "</b>" + (sub ? '<div class="muted">' + sub + "</div>" : "") +
            '</div><button type="button" class="icon-btn neutral" data-close aria-label="Close">Close</button></div><div class="adm-dialog-body">' + body + "</div></div>";
        if (dlg.showModal) { if (!dlg.open) dlg.showModal(); } else dlg.setAttribute("open", "");
        return dlg;
    }

    /* ---------------- Schedule (ReminderSchedule.cs) ---------------- */
    var schedPoll = null;
    function slotText(s) { // "yyyy-MM-dd HH:mm" in Pacific time, shown as written
        var d = parseDate(s); if (!d) return "—";
        return d.toLocaleString([], { weekday: "short", month: "short", day: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" });
    }
    function loadSchedule() {
        if (schedPoll) { clearTimeout(schedPoll); schedPoll = null; }
        return api("schedule").then(function (d) {
            var dis = d.canEdit ? "" : " disabled", dates = (d.dates || []).slice();
            var numIn = function (name, v, min, max) { return '<input class="input input-num" type="number" name="' + name + '" value="' + esc(v) + '" min="' + min + '" max="' + max + '"' + dis + ">"; };
            var form = '<div class="panel-card"><h2>Reminder schedule</h2>' +
                '<p class="sub">Sends verification reminders to pending sign-ups automatically. Times are Pacific time (' + esc(d.zone) + ").</p>" +
                '<form id="schedForm">' +
                '<label class="inline-check"><input type="checkbox" name="enabled" value="1"' + (d.enabled ? " checked" : "") + dis + "><span><b>Schedule is on</b></span></label>" +
                '<div class="rule-step"><b>When</b>' +
                '<label class="sched-opt"><input type="radio" name="mode" value="interval"' + (d.mode !== "dates" ? " checked" : "") + dis + "><span>Every " + numIn("everyDays", d.everyDays, 1, 60) +
                ' days, starting <input class="input input-date" type="date" name="start" value="' + esc(d.start) + '"' + dis + "></span></label>" +
                '<label class="sched-opt"><input type="radio" name="mode" value="dates"' + (d.mode === "dates" ? " checked" : "") + dis + "><span>On these dates:</span></label>" +
                '<div class="sched-dates"><div id="schedChips" class="chips"></div>' +
                (d.canEdit ? '<input class="input input-date" type="date" id="schedAddDate"><button type="button" class="btn" id="schedAddBtn">Add date</button>' : "") + "</div>" +
                '<p>At <input class="input input-time" type="time" name="time" value="' + esc(d.time) + '"' + dis + "> " + esc(d.zone) + "</p></div>" +
                '<div class="rule-step"><b>Limit</b><p>Send at most ' + numIn("maxReminders", d.maxReminders, 1, 10) + " reminders per person. " +
                "If they still haven't confirmed " + numIn("graceDays", d.graceDays, 0, 90) + " days after the last one, move them to <b>Unconfirmed</b> (no more reminders; deleted after the time set in Subscribers → Rules).</p></div>" +
                '<div class="dlg-foot"><span class="form-msg" id="schedMsg" role="status"></span>' +
                (d.canEdit ? '<button type="button" class="btn" id="schedRun" title="Move anyone past the limit, then send reminders to everyone due, right now">Run now</button><button type="submit" class="btn btn-dark">Save schedule</button>' : '<span class="muted">Only the owner can change the schedule.</span>') +
                "</div></form></div>";

            var byN = {}; (d.counts || []).forEach(function (x) { byN[x.reminders] = x.count; });
            var pills = "";
            for (var i = 0; i <= d.maxReminders; i++)
                pills += '<div class="stat-pill' + (i === d.maxReminders ? " warn" : "") + '"><b>' + num(byN[i] || 0) + "</b><span>" + (i === d.maxReminders ? i + "+ reminders (limit)" : i + " reminder" + (i === 1 ? "" : "s")) + "</span></div>";
            pills += '<div class="stat-pill bad"><b>' + num(d.unconfirmed) + "</b><span>Unconfirmed</span></div>";
            var j = d.job || {};
            var status = '<div class="panel-card"><h2>Status</h2>' +
                '<div class="sched-next">' + (d.enabled
                    ? (d.next ? "Next run: <b>" + esc(slotText(d.next)) + " " + esc(d.zone) + "</b>" : "No upcoming dates. Add a date to keep the schedule going.")
                    : "Schedule is <b>off</b>.") +
                (d.lastSlot ? ' <span class="muted">· last scheduled run ' + esc(slotText(d.lastSlot)) + "</span>" : "") + "</div>" +
                (j.running ? '<div class="remind-progress"><b>Sending reminders…</b> ' + num(j.sent) + " sent" + (j.failed ? ", " + num(j.failed) + " failed" : "") + " of " + num(j.total) + "</div>" : "") +
                '<p class="sub">Pending sign-ups by reminders received:</p><div class="stat-pills">' + pills + "</div>" +
                '<p class="sub">If it ran now: <b>' + num(d.readyToMove) + "</b> would move to Unconfirmed · <b>" + num(d.dueNow) + "</b> would get a reminder.</p></div>";

            var hist = (d.history || []).map(function (h) {
                return "<tr><td class=\"nowrap\">" + esc(fmtDate(h.At + "Z", true)) + "</td><td>" + (h.Slot ? "Schedule" : "Run now (" + esc(h.By) + ")") + "</td>" +
                    '<td class="num">' + num(h.Moved) + '</td><td class="num">' + num(h.Queued) + '</td><td class="num">' + num(h.Sent) + '</td><td class="num">' + (h.Failed ? '<span class="tag bad">' + num(h.Failed) + "</span>" : "0") + "</td>" +
                    "<td>" + esc(h.Note || "") + "</td></tr>";
            }).join("");
            var history = '<div class="panel-card"><h2>History</h2><div class="table-wrap"><table class="dt"><thead><tr><th>When</th><th>Trigger</th><th class="num">Moved to Unconfirmed</th><th class="num">Reminders queued</th><th class="num">Sent</th><th class="num">Failed</th><th>Note</th></tr></thead><tbody>' +
                (hist || '<tr><td colspan="7" class="empty">No runs yet.</td></tr>') + "</tbody></table></div></div>";

            mount([form, status, history]);
            if (j.running && current === "schedule") schedPoll = setTimeout(loadSchedule, 5000);

            var chips = $("schedChips");
            function drawChips() {
                chips.innerHTML = dates.length ? dates.map(function (x) {
                    return '<span class="chip">' + esc(new Date(x + "T12:00:00").toLocaleDateString([], { weekday: "short", month: "short", day: "numeric", year: "numeric" })) + (d.canEdit ? ' <button type="button" class="chip-x" data-rm="' + esc(x) + '" aria-label="Remove ' + esc(x) + '">×</button>' : "") + "</span>";
                }).join("") : '<span class="muted">No dates yet.</span>';
            }
            drawChips();
            if (!d.canEdit) return;
            chips.addEventListener("click", function (e) {
                var b = e.target.closest("[data-rm]"); if (!b) return;
                dates = dates.filter(function (x) { return x !== b.getAttribute("data-rm"); }); drawChips();
            });
            $("schedAddBtn").addEventListener("click", function () {
                var v = $("schedAddDate").value; if (!v) return;
                if (dates.indexOf(v) === -1) { dates.push(v); dates.sort(); }
                $("schedAddDate").value = ""; drawChips();
                document.querySelector('#schedForm input[name="mode"][value="dates"]').checked = true;
            });
            var f = $("schedForm"), msg = $("schedMsg");
            f.addEventListener("submit", function (e) {
                e.preventDefault();
                var b = f.querySelector('button[type="submit"]'); b.disabled = true;
                api("saveSchedule", { post: {
                    enabled: f.elements.enabled.checked ? "1" : "0",
                    mode: f.querySelector('input[name="mode"]:checked').value,
                    everyDays: f.elements.everyDays.value, start: f.elements.start.value, time: f.elements.time.value,
                    dates: dates.join(","), maxReminders: f.elements.maxReminders.value, graceDays: f.elements.graceDays.value
                } }).then(function (res) {
                    toast(res.message, !res.ok);
                    if (res.ok) loadSchedule(); else { msg.className = "form-msg is-err"; msg.textContent = res.message; b.disabled = false; }
                }).catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; b.disabled = false; });
            });
            $("schedRun").addEventListener("click", function () {
                if (!window.confirm("Run the reminder schedule now?\n\nThis moves anyone past the limit to Unconfirmed, then emails a reminder to the " + d.dueNow + " pending sign-up" + (d.dueNow === 1 ? "" : "s") + " who are due (uses the saved settings).")) return;
                var rb = $("schedRun"); rb.disabled = true; rb.textContent = "Running…";
                api("runSchedule", { post: {} }).then(function (res) { toast(res.message, !res.ok); loadSchedule(); })
                    .catch(function (err) { toast(err.message, true); rb.disabled = false; rb.textContent = "Run now"; });
            });
        });
    }

    var subSel = {}, ruleMonths = null;
    // Selected-count bar and the header checkbox
    function syncSel(host) {
        var n = Object.keys(subSel).length, bar = host.querySelector("#subBulk");
        if (bar) {
            bar.hidden = n === 0;
            host.querySelector("#subBulkN").textContent = n + " selected";
            var picked = (cache.subscribers || []).filter(function (r) { return subSel[r.email_address]; });
            bar.querySelector('[data-bulk="unconfirmed"]').disabled = !picked.some(function (r) { return !r.unconfirmed; });
            bar.querySelector('[data-bulk="pending"]').disabled = !picked.some(function (r) { return r.unconfirmed; });
        }
        var all = host.querySelector(".sel-all"), boxes = host.querySelectorAll(".row-sel");
        if (all) {
            var on = Array.prototype.filter.call(boxes, function (cb) { return cb.checked; }).length;
            all.checked = boxes.length > 0 && on === boxes.length;
            all.indeterminate = on > 0 && on < boxes.length;
            all.disabled = boxes.length === 0;
        }
    }
    function ruleMonthsText() { return ruleMonths === 0 ? "never (deleting is off in Rules)" : (ruleMonths || 12) + " months"; }

    function dayYear(s) { var d = parseDate(s + "Z"); return d ? d.toLocaleDateString([], { month: "short", day: "numeric", year: "numeric" }) : ""; }

    // Rules: pending → Unconfirmed after the reminders, then deleted (SubscriberRules.cs; runs once a day)
    function showRulesDialog() {
        var dlg = adminDialog("rulesDialog", "Subscriber rules", "For sign-ups that never confirm their email address", '<div class="empty">Loading…</div>');
        api("subrules").then(function (d) {
            ruleMonths = d.deleteMonths;
            var dis = d.canEdit ? "" : " disabled", p = d.preview || {};
            var numIn = function (name, v, min, max) { return '<input class="input input-num" type="number" name="' + name + '" value="' + esc(v) + '" min="' + min + '" max="' + max + '"' + dis + ">"; };
            var last = d.lastRun ? "Last run " + esc(fmtDate(d.lastRun.at, true)) + " (" + esc(d.lastRun.by) + "): " + esc(d.lastRun.result) + "." : "Hasn't run yet.";
            var body = '<form id="ruleForm">' +
                '<label class="inline-check"><input type="checkbox" name="enabled" value="1"' + (d.enabled ? " checked" : "") + dis + "><span><b>Rule is on</b> (runs automatically once a day)</span></label>" +
                '<div class="rule-step"><b>1. Move to Unconfirmed</b><p>A pending sign-up moves to the <b>Unconfirmed</b> category after ' + numIn("reminders", d.reminders, 1, 10) +
                " reminders, " + numIn("graceDays", d.graceDays, 0, 90) + " days after the last one. It gets no more reminders. " +
                "If the person confirms or signs up again, it leaves the category by itself.</p></div>" +
                '<div class="rule-step"><b>2. Delete</b><p>Unconfirmed sign-ups are deleted after ' + numIn("deleteMonths", d.deleteMonths, 0, 60) +
                ' months (0 = never) and added to the <a href="#removed">removal list</a>, which keeps a short record for 12 months.</p>' +
                '<label class="inline-check"><input type="checkbox" name="notify" value="1"' + (d.notify ? " checked" : "") + dis + "> Email them once that their sign-up was removed and that they can sign up again (the privacy policy says we do)</label></div>" +
                (p.error ? '<p class="form-msg is-err">' + esc(p.error) + "</p>" :
                    '<div class="rule-now">Right now: <b>' + num(p.unconfirmed || 0) + "</b> Unconfirmed · <b>" + num(p.toMove || 0) + "</b> would move · <b>" + num(p.toDelete || 0) + "</b> would be deleted <span class=\"muted\">(saved settings)</span></div>") +
                '<p class="muted">' + last + "</p>" +
                (d.canEdit ? "" : '<p class="muted">Only the owner can change or run this rule.</p>') +
                '<div class="dlg-foot"><span class="form-msg" id="ruleMsg" role="status"></span><button type="button" class="btn" data-close>Close</button>' +
                (d.canEdit ? '<button type="button" class="btn" id="ruleRun">Run now</button><button type="submit" class="btn btn-dark">Save rule</button>' : "") +
                "</div></form>";
            dlg.querySelector(".adm-dialog-body").innerHTML = body;
            if (!d.canEdit) return;
            var f = dlg.querySelector("#ruleForm"), msg = dlg.querySelector("#ruleMsg"), run = dlg.querySelector("#ruleRun"), armed = false;
            f.addEventListener("submit", function (e) {
                e.preventDefault();
                var b = f.querySelector('button[type="submit"]'); b.disabled = true;
                api("saveSubRules", { post: {
                    enabled: f.elements.enabled.checked ? "1" : "0", notify: f.elements.notify.checked ? "1" : "0",
                    reminders: f.elements.reminders.value, graceDays: f.elements.graceDays.value, deleteMonths: f.elements.deleteMonths.value
                } }).then(function (res) { toast(res.message, !res.ok); if (res.ok) showRulesDialog(); })
                  .catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; b.disabled = false; });
            });
            run.addEventListener("click", function () {
                if ((p.toDelete || 0) > 0 && !armed) {
                    armed = true; run.className = "btn btn-danger";
                    run.textContent = "Confirm: delete " + num(p.toDelete) + " now";
                    msg.className = "form-msg"; msg.textContent = "Uses the saved settings. Save first if you changed anything.";
                    return;
                }
                run.disabled = true; run.textContent = "Running…";
                api("runSubRules", { post: {} }).then(function (res) {
                    toast(res.message, !res.ok);
                    if (current === "subscribers") loadSubscribers();
                    showRulesDialog();
                }).catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; run.disabled = false; run.textContent = "Run now"; });
            });
        }).catch(function (e) {
            if (e.message !== "auth") dlg.querySelector(".adm-dialog-body").innerHTML = '<p class="form-msg is-err">' + esc(e.message) + "</p>";
        });
    }

    // Remove: pending (never confirmed) sign-ups can be told why, with a link to sign up again
    function confirmRemove(email) {
        var r = (cache.subscribers || []).filter(function (x) { return x.email_address === email; })[0];
        var pending = r && !truthy(r.confirm_email);
        var dlg = adminDialog("removeDialog", "Remove subscriber", esc(email),
            '<p>Remove <b>' + esc(email) + "</b> from wildfire alerts? Any alert that hasn't been sent yet is cancelled, and they're added to the " +
            '<a href="#removed">removal list</a>.</p>' +
            (pending ? '<label class="inline-check"><input type="checkbox" id="rmNotify" checked> Email them that they\'ve been removed because their email address was never confirmed, and that they can sign up again any time</label>'
                     : '<p class="muted">This subscriber is verified, so no email is sent.</p>') +
            '<div class="dlg-foot"><button type="button" class="btn" data-close>Cancel</button><button type="button" class="btn btn-danger" id="rmGo">Remove</button></div>');
        dlg.querySelector("#rmGo").addEventListener("click", function () {
            var btn = this, notify = pending && dlg.querySelector("#rmNotify").checked;
            btn.disabled = true; btn.textContent = notify ? "Emailing and removing…" : "Removing…";
            api("deleteSubscriber", { post: { email: email, notify: notify ? "1" : "0" } }).then(function (res) {
                toast(res.message, !res.ok);
                dlg.close();
                if (res.ok && current === "subscribers") loadSubscribers();
            }).catch(function (err) { toast(err.message, true); btn.disabled = false; btn.textContent = "Remove"; });
        });
    }

    // Everything about one subscriber
    function showSubscriber(email) {
        var dlg = adminDialog("subDialog", "Subscriber details", esc(email), '<div class="loading-block" style="height:160px"></div>');
        dlg.classList.add("adm-dialog-wide");
        api("subscriber", { query: { email: email } }).then(function (d) {
            var body = dlg.querySelector(".adm-dialog-body"); if (!body) return;
            if (!d.ok) { body.innerHTML = '<p class="empty">' + esc(d.message) + "</p>"; return; }
            var s = d.sub || {}, verified = truthy(s.confirm_email), la = Number(s.latitude), lo = Number(s.longitude);
            var src = s.location_source === "gps" ? "Current location" : s.location_source === "zip" ? "ZIP centre" : (s.home_address || s.update_home_address) ? "Street address" : "—";
            var item = function (label, value) { return "<div><dt>" + esc(label) + "</dt><dd>" + (value === "" || value == null ? '<span class="muted">—</span>' : value) + "</dd></div>"; };
            var at = d.alertTotals || {}, app = d.app;
            var status = verified ? '<span class="tag ok">Verified</span>' : '<span class="tag wait">Pending</span>';
            if (d.suppressed) status += ' <span class="tag bad" title="Used the Unsubscribe link: no emails are sent">Unsubscribed from emails</span>';
            if (String(s.email_alerts) === "0" || s.email_alerts === false) status += ' <span class="tag neutral">Emails off (app alerts only)</span>';

            var html = '<div class="sd-actions">' + status +
                ' <a class="icon-btn neutral" href="mailto:' + esc(email) + '">Email</a>' +
                (!verified ? ' <button type="button" class="icon-btn neutral" data-sd="remind">Send reminder</button>' : "") +
                ' <button type="button" class="icon-btn neutral" data-sd="history">Email history</button>' +
                ' <button type="button" class="icon-btn" data-sd="remove">Remove</button></div>';

            html += '<h4 class="sd-h">Sign-up</h4><dl class="sd-grid">' +
                item("Signed up", esc(fmtDate(s.date_subscribe, true))) +
                item("Signed up from", app && Number(app.phones) > 0 && verified && !s.ip ? "Phone app" : app && Number(app.phones) > 0 ? "Website, also uses the phone app" : "Website") +
                item("Reminders", Number(s.reminder_count) ? num(s.reminder_count) + " sent, last " + esc(fmtDate(s.reminder_sent_at + "Z", true)) : (verified ? "" : "None yet")) +
                item("Sign-up IP", s.ip ? '<span class="mono">' + esc(s.ip) + '</span> <a href="https://ipinfo.io/' + encodeURIComponent(s.ip) + '" target="_blank" rel="noopener noreferrer" title="Opens ipinfo.io: approximate city and internet provider">Look up</a>' : "") +
                "</dl>";

            html += '<h4 class="sd-h">Location</h4><dl class="sd-grid">' +
                item("ZIP code", s.zipcode ? esc(s.zipcode) + (d.place ? ' <span class="muted">' + esc(d.place) + "</span>" : "") : "") +
                item("Alert radius", esc(Number(s.alert_radius) || 10) + " miles") +
                item("Lat / Long", la || lo ? '<a href="https://www.google.com/maps?q=' + la.toFixed(5) + "," + lo.toFixed(5) + '" target="_blank" rel="noopener">' + la.toFixed(4) + ", " + lo.toFixed(4) + "</a>" : '<span class="muted">No location yet: no alerts until it has one</span>') +
                item("Measured from", esc(src)) +
                (s.home_address || s.update_home_address ? item("Street address", esc(s.home_address || s.update_home_address)) : "") +
                "</dl>";

            if (app) {
                html += '<h4 class="sd-h">Phone app &amp; chat</h4><dl class="sd-grid">' +
                    item("Chat name", esc(app.display_name || "") + (truthy(app.banned) ? ' <span class="tag bad">Banned</span>' : "")) +
                    item("Phones", Number(app.phones) ? num(app.phones) + " (" + esc(String(app.platforms || "").replace("ios", "iPhone").replace("android", "Android")) + ")" : "Not signed in on a phone") +
                    item("Last used the app", app.app_last_seen ? esc(fmtDate(app.app_last_seen + "Z", true)) : "") +
                    item("Chat groups", num(app.chat_groups || 0)) +
                    "</dl>";
            }

            html += '<h4 class="sd-h">Wildfire alerts <span class="muted">' + num(at.sent || 0) + " sent" + (Number(at.total) > Number(at.sent || 0) ? ", " + num(at.total - (at.sent || 0)) + " waiting" : "") + "</span></h4>";
            html += (d.alerts || []).length ? '<div class="table-wrap"><table class="dt"><thead><tr><th class="nosort">Fire</th><th class="nosort">Distance</th><th class="nosort">Risk</th><th class="nosort">Date</th></tr></thead><tbody>' +
                d.alerts.map(function (a) {
                    return "<tr><td>" + esc(a.fire_name) + (truthy(a.sent) ? "" : ' <span class="tag neutral">Not sent yet</span>') + "</td><td class=\"nowrap\">" + esc(Number(a.distance_miles).toFixed(1)) + " mi " + esc(a.home_location || "") +
                        "</td><td>" + esc(a.risk_level || "") + "</td><td class=\"nowrap\">" + esc(fmtDate(a.date_checked, true)) + "</td></tr>";
                }).join("") + "</tbody></table></div>" : '<p class="muted">No fires within their radius yet.</p>';

            html += '<h4 class="sd-h">Recent emails</h4>' + ((d.emails || []).length ? '<div class="table-wrap"><table class="dt"><thead><tr><th class="nosort">Sent</th><th class="nosort">Email</th><th class="nosort">Delivery</th><th class="nosort">Opened</th><th class="nosort">Clicked</th></tr></thead><tbody>' +
                d.emails.map(function (r) {
                    return "<tr><td class=\"nowrap\">" + esc(fmtDate(r.sent_at + "Z", true)) + "</td><td>" + esc(KIND[r.kind] || r.kind) + '<div class="muted">' + esc(r.subject || "") + "</div></td><td>" +
                        (r.status === "sent" ? '<span class="tag ok">Sent</span>' : r.status === "failed" ? '<span class="tag bad">Failed</span>' : '<span class="tag neutral">' + esc(r.status) + "</span>") + "</td><td class=\"nowrap\">" +
                        (r.opened_at ? esc(fmtDate(r.opened_at + "Z")) : '<span class="muted">—</span>') + "</td><td class=\"nowrap\">" + (r.clicked_at ? esc(fmtDate(r.clicked_at + "Z")) : '<span class="muted">—</span>') + "</td></tr>";
                }).join("") + "</tbody></table></div>" : '<p class="muted">No emails recorded yet.</p>');
            html += '<p class="adm-hint">The IP address is where they signed up from, not necessarily where they live. &ldquo;Look up&rdquo; opens ipinfo.io in a new tab with the approximate city and internet provider.</p>';
            body.innerHTML = html;
            body.onclick = function (e) {
                var b = e.target.closest("[data-sd]"); if (!b) return;
                var act = b.getAttribute("data-sd");
                if (act === "history") { dlg.close(); showEmailHistory(email); }
                else if (act === "remove") { dlg.close(); confirmRemove(email); }
                else if (act === "remind") {
                    if (!window.confirm("Email " + email + " a reminder with their verification link?")) return;
                    b.disabled = true; b.textContent = "Sending…";
                    api("remindSubscriber", { post: { email: email } }).then(function (res) { toast(res.message, !res.ok); b.textContent = res.ok ? "Reminder sent" : "Send reminder"; b.disabled = res.ok; })
                        .catch(function (err) { toast(err.message, true); b.disabled = false; b.textContent = "Send reminder"; });
                }
            };
        }).catch(function (err) { var b = dlg.querySelector(".adm-dialog-body"); if (b) b.innerHTML = '<p class="empty">' + esc(err.message) + "</p>"; });
    }

    // Owners: email all subscribers about a privacy policy update
    function showPolicyDialog() {
        var dlg = adminDialog("policyDialog", "Email a privacy policy update", "Goes to all subscribers who accept emails", '<div class="loading-block" style="height:160px"></div>');
        dlg.classList.add("adm-dialog-wide");
        api("policystatus").then(function (st) {
            var body = dlg.querySelector(".adm-dialog-body"); if (!body) return;
            var last = "";
            if (st.job && st.job.lastSent) {
                var parts = String(st.job.lastSent).split("|");
                last = '<p class="dlg-warn">Last sent ' + esc(fmtDate(parts[0], true)) + " to " + num(parts[1] || 0) + " subscribers" + (parts[2] ? " by " + esc(parts[2]) : "") + ". Make sure you aren't sending the same update twice.</p>";
            }
            if (st.job && st.job.running) { body.innerHTML = '<p>The policy email is being sent right now. Close this window to watch the progress.</p>'; watchPolicy(); return; }
            body.innerHTML = last +
                '<label class="field"><span class="field-label">Subject</span><input class="input" id="plSubject" maxlength="150" value="' + esc(st.subject) + '"></label>' +
                '<label class="field"><span class="field-label">Message</span><textarea class="input" id="plMessage" rows="13" maxlength="5000">' + esc(st.message) + "</textarea>" +
                '<span class="field-help">Plain text. A blank line starts a new paragraph; lines starting with &bull; become a list. A &ldquo;Read the privacy policy&rdquo; button and an Unsubscribe link are added at the bottom.</span></label>' +
                '<label class="inline-check"><input type="checkbox" id="plPending"> Also send to pending subscribers who never confirmed their email (' + num(st.pending || 0) + ")</label>" +
                '<p class="muted" id="plCount"></p>' +
                '<div class="dlg-foot"><button type="button" class="btn" data-close>Cancel</button><button type="button" class="btn btn-dark" id="plSend">Send</button></div>';
            var count = function () {
                var n = (st.verified || 0) + (dlg.querySelector("#plPending").checked ? (st.pending || 0) : 0);
                dlg.querySelector("#plCount").textContent = "Sends to " + n.toLocaleString() + " subscriber" + (n === 1 ? "" : "s") + ", one every 2 seconds (about " + Math.max(1, Math.ceil(n * 2 / 60)) + " min). People who turned emails off or unsubscribed are skipped.";
                dlg.querySelector("#plSend").textContent = "Send to " + n.toLocaleString();
                return n;
            };
            count();
            dlg.querySelector("#plPending").addEventListener("change", count);
            dlg.querySelector("#plSend").addEventListener("click", function () {
                var btn = this, n = count();
                if (!window.confirm("Email this privacy policy update to " + n.toLocaleString() + " subscriber" + (n === 1 ? "" : "s") + " now?")) return;
                btn.disabled = true; btn.textContent = "Starting…";
                api("policyEmail", { post: { subject: dlg.querySelector("#plSubject").value, message: dlg.querySelector("#plMessage").value, pending: dlg.querySelector("#plPending").checked ? "1" : "0" } }).then(function (res) {
                    toast(res.message, !res.ok);
                    if (res.ok) { dlg.close(); watchPolicy(); } else { btn.disabled = false; count(); }
                }).catch(function (err) { toast(err.message, true); btn.disabled = false; count(); });
            });
        }).catch(function (err) { var b = dlg.querySelector(".adm-dialog-body"); if (b) b.innerHTML = '<p class="empty">' + esc(err.message) + "</p>"; });
    }
    var policyTimer = null;
    function watchPolicy() {
        clearTimeout(policyTimer);
        api("policystatus").then(function (d) {
            var st = d.job || {}, box = $("policyProgress"); if (!box) return;
            var done = st.sent + st.failed, pct = st.total ? Math.round(done / st.total * 100) : 0;
            box.hidden = false;
            box.innerHTML = '<div class="rp-text"><b>' + (st.running ? "Sending the privacy policy update…" : "Privacy policy update sent") + "</b> " +
                num(st.sent) + " sent" + (st.failed ? ", <span style=\"color:var(--danger)\">" + num(st.failed) + " failed</span>" : "") + " of " + num(st.total) +
                (st.failed && st.lastError ? '<div class="muted">Last error: ' + esc(st.lastError) + "</div>" : "") + "</div>" +
                '<div class="rp-bar"><i style="width:' + pct + '%"></i></div>';
            if (st.running) policyTimer = setTimeout(watchPolicy, 4000);
        }).catch(function () { });
    }

    /* ---------------- removal list ---------------- */
    function loadRemoved() {
        return api("removed").then(function (rows) {
            var t = table("removed", rows, [
                { key: "email", label: "Email" },
                { key: "zipcode", label: "ZIP", cls: "nowrap" },
                { key: "was_confirmed", label: "Was", cls: "nowrap", sort: function (r) { return truthy(r.was_confirmed) ? 1 : 0; }, html: function (r) {
                    return truthy(r.was_confirmed) ? '<span class="tag ok">Verified</span>' : '<span class="tag wait">Pending</span>';
                } },
                { key: "subscribed_at", label: "Signed up", cls: "nowrap", html: function (r) { return r.subscribed_at ? fmtDate(r.subscribed_at, true) : '<span class="muted">—</span>'; } },
                { key: "reason", label: "Reason" },
                { key: "removed_by", label: "Removed by", cls: "nowrap", html: function (r) {
                    return r.removed_by === "self" ? '<span class="muted">Themselves</span>' : r.removed_by === "app" ? '<span class="muted">Themselves (app)</span>' : esc(r.removed_by || "");
                } },
                { key: "removed_at", label: "Removed", cls: "nowrap", html: function (r) { return fmtDate(r.removed_at + "Z", true); } },
                { key: "notice", label: "Removal email", cls: "nowrap", html: function (r) {
                    if (r.notice === "sent") return '<span class="tag ok">Sent</span>';
                    if (r.notice === "failed") return '<span class="tag bad">Failed</span>';
                    return '<span class="muted">—</span>';
                } }
            ], {
                search: ["email", "zipcode", "reason", "removed_by"], placeholder: "Search email, ZIP or reason…", sort: "removed_at",
                filters: [
                    { key: "all", label: "All removals" },
                    { key: "unconfirmed", label: "Email not confirmed", test: function (r) { return r.reason === "Email not confirmed"; } },
                    { key: "admin", label: "Removed by admin", test: function (r) { return r.removed_by !== "self" && r.removed_by !== "app"; } },
                    { key: "self", label: "Unsubscribed themselves", test: function (r) { return r.removed_by === "self" || r.removed_by === "app"; } }
                ],
                actions: '<a class="btn" href="#subscribers">&larr; Back to subscribers</a>',
                empty: "Nobody has been removed yet."
            });
            var note = '<p class="adm-hint">People land here when an admin removes them, or when they unsubscribe with the email link or in the app. Only the email, ZIP, dates and reason are kept (no IP or map location), for 12 months. Someone who signs up again is taken off this list.</p>';
            mount([t, note]);
        });
    }
    // Subscriber table column → CSV fields (server whitelists them too)
    var CSV_FOR = {
        email_address: ["email_address"], home_address: ["home_address"], zipcode: ["zipcode"], alert_radius: ["alert_radius"], latitude: ["latitude", "longitude", "location_source"], confirm_email: ["confirm_email", "reminder_count"],
        date_subscribe: ["date_subscribe"], alerts_sent: ["alerts_sent"], last_sent_at: ["last_kind", "last_sent_at"], last_status: ["last_status"],
        last_opened_at: ["last_opened_at"], last_clicked_at: ["last_clicked_at"], emails_sent: ["emails_sent", "emails_opened", "emails_clicked"]
    };

    function showEmailHistory(email) {
        var dlg = document.getElementById("histDialog");
        if (!dlg) {
            dlg = document.createElement("dialog");
            dlg.id = "histDialog"; dlg.className = "adm-dialog";
            document.body.appendChild(dlg);
            dlg.addEventListener("click", function (e) { if (e.target === dlg || e.target.closest("[data-close]")) dlg.close(); });
        }
        dlg.innerHTML = '<div class="adm-dialog-in"><div class="adm-dialog-head"><div><b>Email history</b><div class="muted">' + esc(email) + '</div></div><button type="button" class="icon-btn neutral" data-close aria-label="Close">Close</button></div><div class="adm-dialog-body"><div class="loading-block" style="height:80px"></div></div></div>';
        if (dlg.showModal) { if (!dlg.open) dlg.showModal(); } else dlg.setAttribute("open", "");
        api("emailHistory", { post: { email: email } }).then(function (d) {
            var rows = d.rows || [];
            var body = dlg.querySelector(".adm-dialog-body"); if (!body) return;
            body.innerHTML = !d.ok ? '<p class="empty">' + esc(d.message) + "</p>" : rows.length ? '<div class="table-wrap"><table class="dt"><thead><tr><th class="nosort">Sent</th><th class="nosort">Email</th><th class="nosort">Delivery</th><th class="nosort">Opened</th><th class="nosort">Clicked</th></tr></thead><tbody>' +
                rows.map(function (r) {
                    return "<tr><td class=\"nowrap\">" + esc(fmtDate(r.sent_at + "Z", true)) + "</td><td>" + esc(KIND[r.kind] || r.kind) + '<div class="muted">' + esc(r.subject || "") + "</div></td><td>" +
                        (r.status === "sent" ? '<span class="tag ok">Sent</span>' : r.status === "failed" ? '<span class="tag bad">Failed</span><div class="muted err-line">' + esc(r.error || "") + "</div>" : '<span class="tag neutral">' + esc(r.status) + "</span>") + "</td><td class=\"nowrap\">" +
                        (r.opened_at ? esc(fmtDate(r.opened_at + "Z")) + (Number(r.open_count) > 1 ? ' <span class="muted">(' + num(r.open_count) + "×)</span>" : "") : '<span class="muted">—</span>') + "</td><td class=\"nowrap\">" +
                        (r.clicked_at ? esc(fmtDate(r.clicked_at + "Z")) + (Number(r.click_count) > 1 ? ' <span class="muted">(' + num(r.click_count) + "×)</span>" : "") : '<span class="muted">—</span>') + "</td></tr>";
                }).join("") + "</tbody></table></div>" : '<p class="empty">No emails recorded for this address yet. Tracking starts with emails sent after this update.</p>';
        }).catch(function (err) { var b = dlg.querySelector(".adm-dialog-body"); if (b) b.innerHTML = '<p class="empty">' + esc(err.message) + "</p>"; });
    }
    // Same rules as the server's "Remind all pending" (so the button count matches)
    function remindEligible(r) {
        if (truthy(r.confirm_email) || r.unconfirmed) return false;
        if ((Number(r.reminder_count) || 0) >= 3) return false;
        if (r.reminder_sent_at && hoursSince(r.reminder_sent_at + "Z") < 24 * 7) return false;
        if (r.date_subscribe && hoursSince(r.date_subscribe) > 24 * 365) return false;
        return true;
    }
    var remindTimer = null, remindWasRunning = false;
    function watchReminders() {
        clearTimeout(remindTimer);
        api("reminderstatus").then(function (st) {
            var box = $("remindProgress"); if (!box) return;
            var done = st.sent + st.failed, pct = st.total ? Math.round(done / st.total * 100) : 0;
            box.hidden = false;
            box.innerHTML = '<div class="rp-text"><b>' + (st.running ? "Sending reminders…" : "Reminders finished") + "</b> " +
                num(st.sent) + " sent" + (st.failed ? ", <span style=\"color:var(--danger)\">" + num(st.failed) + " failed</span>" : "") + " of " + num(st.total) +
                (st.failed && st.lastError ? '<div class="muted">Last error: ' + esc(st.lastError) + "</div>" : "") + "</div>" +
                '<div class="rp-bar"><i style="width:' + pct + '%"></i></div>';
            if (st.running) { remindWasRunning = true; remindTimer = setTimeout(watchReminders, 3000); }
            else if (remindWasRunning) { remindWasRunning = false; if (current === "subscribers") setTimeout(loadSubscribers, 400); } // refresh the "Reminded" labels once
        }).catch(function () { });
    }

    /* ---------------- install requests ---------------- */
    function telHref(p) { return "tel:" + String(p || "").replace(/[^\d+]/g, ""); }
    function loadRequests() {
        return api("requests").then(function (d) {
            var rows = d.rows || [], statuses = d.statuses || ["New", "Contacted", "Scheduled", "Done", "Not a fit"];
            setRequestsBadge(rows.filter(function (r) { return r.status === "New"; }).length);
            var t = table("requests", rows, [
                { key: "created_at", label: "Received", cls: "nowrap", html: function (r) { return fmtDate(r.created_at, true) + (r.status === "New" && hoursSince(r.created_at) < 48 ? ' <span class="tag new">New</span>' : ""); } },
                { key: "name", label: "Name", html: function (r) { return "<b>" + esc(r.name) + "</b>" + (r.message ? '<div class="req-msg">' + esc(r.message) + "</div>" : ""); } },
                { key: "phone", label: "Contact", cls: "req-contact", html: function (r) {
                    return (r.phone ? '<a href="' + esc(telHref(r.phone)) + '">' + esc(r.phone) + "</a>" : "") +
                        (r.email ? '<a href="mailto:' + esc(r.email) + '?subject=' + encodeURIComponent("Your WildFireCheck installation request") + '">' + esc(r.email) + "</a>" : "") +
                        '<span class="muted">Prefers ' + esc((r.contact_label || "").toLowerCase()) + " · " + esc(r.time_label || "") + "</span>";
                } },
                { key: "zip", label: "ZIP", cls: "nowrap", html: function (r) { return '<a href="/?zip=' + esc(r.zip) + '" target="_blank" rel="noopener">' + esc(r.zip) + "</a>"; } },
                { key: "need", label: "Needs", html: function (r) { return esc(r.need_label || r.need); } },
                { key: "status", label: "Status", sort: function (r) { return statuses.indexOf(r.status); }, html: function (r) {
                    return '<select class="status-select" data-id="' + esc(r.id) + '" data-s="' + esc(r.status) + '" aria-label="Status">' +
                        statuses.map(function (s) { return '<option' + (s === r.status ? " selected" : "") + ">" + esc(s) + "</option>"; }).join("") + "</select>";
                } },
                { key: "_act", label: "Action", nosort: true, html: function (r) { return '<button type="button" class="icon-btn" data-delreq="' + esc(r.id) + '">Delete</button>'; } }
            ], {
                search: ["name", "phone", "email", "zip", "message"], placeholder: "Search name, phone, email, ZIP…", sort: "created_at",
                filters: [
                    { key: "open", label: "Open (not done)", test: function (r) { return r.status !== "Done" && r.status !== "Not a fit"; } },
                    { key: "New", label: "New", test: function (r) { return r.status === "New"; } },
                    { key: "Contacted", label: "Contacted", test: function (r) { return r.status === "Contacted"; } },
                    { key: "Scheduled", label: "Scheduled", test: function (r) { return r.status === "Scheduled"; } },
                    { key: "Done", label: "Done", test: function (r) { return r.status === "Done"; } },
                    { key: "all", label: "All requests" }
                ],
                empty: "No installation requests yet. They'll appear here when someone fills in the form on the installation page."
            });
            t.addEventListener("change", function (e) {
                var sel = e.target.closest(".status-select"); if (!sel) return;
                var id = sel.getAttribute("data-id"), status = sel.value;
                sel.disabled = true;
                api("setRequestStatus", { post: { id: id, status: status } }).then(function (res) {
                    toast(res.message, !res.ok);
                    if (res.ok) {
                        sel.setAttribute("data-s", status);
                        var row = rows.filter(function (r) { return String(r.id) === String(id); })[0];
                        if (row) row.status = status;
                        setRequestsBadge(rows.filter(function (r) { return r.status === "New"; }).length);
                    }
                }).catch(function (err) { toast(err.message, true); }).then(function () { sel.disabled = false; });
            });
            t.addEventListener("click", function (e) {
                var b = e.target.closest("[data-delreq]"); if (!b) return;
                if (!window.confirm("Delete this installation request?")) return;
                b.disabled = true;
                api("deleteRequest", { post: { id: b.getAttribute("data-delreq") } }).then(function (res) { toast(res.message, !res.ok); if (res.ok) loadRequests(); })
                    .catch(function (err) { toast(err.message, true); b.disabled = false; });
            });
            mount([t]);
        });
    }

    /* ---------------- community moderation ---------------- */
    function loadCommunity() {
        return api("community").then(function (d) {
            var st = d.stats || {}, reports = d.reports || [], groups = d.groups || [];
            var nb = $("navCommunity"); if (nb) { nb.textContent = st.reported || 0; nb.hidden = !Number(st.reported); }
            var kpis = '<div class="kpis">' +
                kpi("Groups", num(st.groups_count), "neighborhood chats") +
                kpi("Members", num(st.users_count), "verified chat users") +
                kpi("Messages (24h)", num(st.messages_24h), "") +
                kpi("Reported", num(st.reported), "awaiting review") + "</div>";
            var rt = table("cmreports", reports, [
                { key: "created_at", label: "Posted", cls: "nowrap", html: function (r) { return fmtDate(r.created_at + "Z", true); } },
                { key: "body", label: "Message", cls: "wrap", html: function (r) {
                    var img = cmMedia(r.image_id, r.media_type, 'style="display:block;max-width:180px;max-height:140px;border-radius:8px;margin-bottom:6px"');
                    return img + esc(r.body) + (r.reasons ? '<div class="muted">Reasons: ' + esc(r.reasons) + "</div>" : "");
                } },
                { key: "display_name", label: "Author", html: function (r) { return "<b>" + esc(r.display_name) + '</b><div class="muted">' + esc(r.email) + "</div>" + (truthy(r.banned) ? '<span class="tag bad">Banned</span>' : ""); } },
                { key: "group_name", label: "Group", html: function (r) { return '<a href="/community/' + esc(r.slug) + '" target="_blank" rel="noopener">' + esc(r.group_name) + "</a>"; } },
                { key: "report_count", label: "Reports", cls: "num", html: function (r) { return num(r.report_count) + (truthy(r.hidden) ? ' <span class="tag wait">Auto-hidden</span>' : ""); } },
                { key: "_act", label: "Action", nosort: true, cls: "nowrap", html: function (r) {
                    return '<button type="button" class="icon-btn" data-cma="cmdeletemessage" data-id="' + esc(r.id) + '">Delete</button> ' +
                        '<button type="button" class="icon-btn" data-cma="cmrestoremessage" data-id="' + esc(r.id) + '">Keep</button> ' +
                        (truthy(r.banned) ? "" : '<button type="button" class="icon-btn" data-cma="cmbanuser" data-id="' + esc(r.user_id) + '" data-banned="1" data-confirm="Ban ' + esc(r.display_name) + ' from Community Chat and hide all their messages?">Ban user</button>');
                } }
            ], { search: ["body", "display_name", "email", "group_name"], placeholder: "Search reported messages…", sort: "report_count", empty: "No reported messages. 👍" });
            var gt = table("cmgroups", groups, [
                { key: "name", label: "Group", html: function (r) { return '<a href="#group/' + esc(r.id) + '" title="Members and live chat"><b>' + esc(r.name) + "</b></a>" + (truthy(r.hidden) ? ' <span class="tag wait">Hidden</span>' : "") + '<div class="muted">' + esc(r.place_label || "") + " · " + esc(r.radius_mi) + " mi · <a href=\"/community/" + esc(r.slug) + '" target="_blank" rel="noopener">public page ↗</a></div>'; } },
                { key: "creator", label: "Organizer", html: function (r) { return esc(r.creator) + '<div class="muted">' + esc(r.creator_email) + "</div>"; } },
                { key: "members", label: "Members", cls: "num" },
                { key: "messages", label: "Messages", cls: "num" },
                { key: "last_message_at", label: "Last active", cls: "nowrap", html: function (r) { return r.last_message_at ? fmtDate(r.last_message_at + "Z", true) : '<span class="muted">—</span>'; } },
                { key: "created_at", label: "Created", cls: "nowrap", html: function (r) { return fmtDate(r.created_at + "Z", true); } },
                { key: "_act", label: "Action", nosort: true, cls: "nowrap", html: function (r) {
                    return '<a class="icon-btn neutral" href="#group/' + esc(r.id) + '">Open</a> ' +
                        '<button type="button" class="icon-btn" data-cma="cmhidegroup" data-id="' + esc(r.id) + '" data-hidden="' + (truthy(r.hidden) ? "0" : "1") + '">' + (truthy(r.hidden) ? "Unhide" : "Hide") + "</button> " +
                        '<button type="button" class="icon-btn" data-cma="cmdeletegroup" data-id="' + esc(r.id) + '" data-confirm="Delete the group ' + esc(r.name) + '? Its chat will no longer be available.">Delete</button>';
                } }
            ], { search: ["name", "place_label", "creator", "creator_email"], placeholder: "Search groups…", sort: "created_at", empty: "No groups yet." });
            var wrap = document.createElement("div");
            wrap.innerHTML = kpis + '<h2 style="font-size:1.05rem;margin:18px 0 10px">Reported messages</h2>';
            wrap.appendChild(rt);
            wrap.insertAdjacentHTML("beforeend", '<h2 style="font-size:1.05rem;margin:26px 0 10px">Groups</h2>');
            wrap.appendChild(gt);
            wrap.addEventListener("click", function (e) {
                var b = e.target.closest("[data-cma]"); if (!b) return;
                var conf = b.getAttribute("data-confirm");
                if (conf && !window.confirm(conf)) return;
                var post = { id: b.getAttribute("data-id") };
                if (b.hasAttribute("data-hidden")) post.hidden = b.getAttribute("data-hidden");
                if (b.hasAttribute("data-banned")) post.banned = b.getAttribute("data-banned");
                b.disabled = true;
                api(b.getAttribute("data-cma"), { post: post }).then(function (res) { toast(res.message, !res.ok); loadCommunity(); })
                    .catch(function (err) { toast(err.message, true); b.disabled = false; });
            });
            mount([wrap]);
        });
    }

    /* ---------------- alerts ---------------- */
    function riskTag(r) {
        var v = String(r || "").toUpperCase();
        var cls = v === "EXTREME" || v === "HIGH" ? "bad" : v === "MEDIUM" ? "wait" : v ? "ok" : "neutral";
        return v ? '<span class="tag ' + cls + '">' + esc(v) + "</span>" : val(null);
    }
    // Alerts sent: every subscriber/fire match, with when it went out and what happened to the email and the phone notification.
    // Times in this table are Pacific (as stored); email opens/clicks come from email_log (UTC).
    function loadAlerts() {
        return api("alerts").then(function (rows) {
            var delivery = function (r) {
                if (!truthy(r.sent)) return "pending";
                return r.email_status || (r.email_log_status === "sent" || r.email_log_status === "failed" ? r.email_log_status : "old");
            };
            var t = table("alerts", rows, [
                { key: "date_checked", label: "Matched", cls: "nowrap", html: function (r) { return fmtDate(r.date_checked, true); } },
                { key: "sent_at", label: "Sent", cls: "nowrap", sort: function (r) { return r.sent_at || (truthy(r.sent) ? "" : null); }, html: function (r) {
                    if (!truthy(r.sent)) return '<span class="tag wait">Pending</span>';
                    return r.sent_at ? esc(fmtDate(r.sent_at, true)) : '<span class="muted" title="Sent before delivery tracking was added">Sent</span>';
                } },
                { key: "email_address", label: "Subscriber" },
                { key: "fire_name", label: "Fire", html: function (r) { return "<b>" + esc(r.fire_name) + "</b>"; } },
                { key: "distance_miles", label: "Distance", cls: "num", sort: function (r) { return Number(r.distance_miles); }, html: function (r) { return r.distance_miles == null ? val(null) : Number(r.distance_miles).toFixed(1) + " mi"; } },
                { key: "risk_level", label: "Risk", html: function (r) { return riskTag(r.risk_level); } },
                { key: "wind_exposure", label: "Wind exposure", hidden: true },
                { key: "email_status", label: "Delivery", cls: "nowrap", sort: function (r) { return delivery(r); }, html: function (r) {
                    var d = delivery(r);
                    if (d === "pending") return '<span class="muted">—</span>';
                    if (d === "sent") return '<span class="tag ok" title="Accepted by your mail server">Sent</span>';
                    if (d === "failed") return '<span class="tag bad" title="' + esc(r.email_error || "The mail server refused this email") + '">Failed</span>' + (r.email_error ? '<div class="muted err-line">' + esc(String(r.email_error).slice(0, 80)) + "</div>" : "");
                    if (d === "off") return '<span class="tag neutral" title="The person turned off email alerts in the phone app">Email off</span>';
                    return '<span class="muted" title="Sent before delivery tracking was added">—</span>';
                } },
                { key: "opened_at", label: "Opened", cls: "nowrap", sort: function (r) { return r.opened_at || (delivery(r) === "sent" ? "" : null); }, html: function (r) {
                    if (delivery(r) !== "sent" || !r.email_token) return '<span class="muted">—</span>';
                    if (r.opened_at) return '<span class="tag ok">Opened' + (Number(r.open_count) > 1 ? " " + num(r.open_count) + "×" : "") + '</span><div class="muted">' + esc(fmtDate(r.opened_at + "Z")) + "</div>";
                    return r.sent_at && hoursSince(r.sent_at) > 48 ? '<span class="tag wait" title="Not opened after 2 days: maybe in Spam, unread, or images blocked">Not opened</span>' : '<span class="muted">Not yet</span>';
                } },
                { key: "clicked_at", label: "Clicked", cls: "nowrap", sort: function (r) { return r.clicked_at || (delivery(r) === "sent" ? "" : null); }, html: function (r) {
                    if (delivery(r) !== "sent" || !r.email_token) return '<span class="muted">—</span>';
                    return r.clicked_at ? '<span class="tag ok">Clicked' + (Number(r.click_count) > 1 ? " " + num(r.click_count) + "×" : "") + '</span><div class="muted">' + esc(fmtDate(r.clicked_at + "Z")) + "</div>" : '<span class="muted">No</span>';
                } },
                { key: "push_count", label: "Phone", cls: "nowrap", sort: function (r) { return r.push_count == null ? null : Number(r.push_count); }, html: function (r) {
                    if (r.push_count == null) return '<span class="muted">—</span>';
                    return Number(r.push_count) > 0 ? '<span class="tag ok" title="Phone notification delivered">' + num(r.push_count) + " phone" + (Number(r.push_count) === 1 ? "" : "s") + "</span>" : '<span class="muted" title="No phone registered, or push is off">None</span>';
                } }
            ], {
                search: ["email_address", "fire_name", "zipcode"], placeholder: "Search email or fire…", sort: "date_checked",
                filters: [
                    { key: "all", label: "All matches" },
                    { key: "sent", label: "Sent", test: function (r) { return truthy(r.sent); } },
                    { key: "pending", label: "Pending", test: function (r) { return !truthy(r.sent); } },
                    { key: "failed", label: "Email failed", test: function (r) { return delivery(r) === "failed"; } },
                    { key: "notopened", label: "Email not opened", test: function (r) { return delivery(r) === "sent" && r.email_token && !r.opened_at; } },
                    { key: "opened", label: "Email opened", test: function (r) { return !!r.opened_at; } },
                    { key: "clicked", label: "Link clicked", test: function (r) { return !!r.clicked_at; } },
                    { key: "phone", label: "Reached a phone", test: function (r) { return Number(r.push_count) > 0; } }
                ],
                empty: "No alert matches yet. Showing the latest 1,000."
            });
            var note = '<p class="adm-hint"><b>Delivery</b> is the email; <b>Phone</b> is the app notification. <i>Opened</i> is an estimate (some mail apps block images, Apple Mail opens automatically); <i>Clicked</i> is reliable. Alerts sent before this update show only &ldquo;Sent&rdquo;.</p>';
            mount([t, note]);
        });
    }

    /* ---------------- community updates ---------------- */
    function loadUpdates() {
        return api("updates").then(function (rows) {
            var t = table("updates", rows, [
                { key: "post_date", label: "Posted", cls: "nowrap", html: function (r) { return fmtDate(r.post_date, true); } },
                { key: "fire_name", label: "Fire", html: function (r) { return "<b>" + esc(r.fire_name) + "</b>"; } },
                { key: "comment_text", label: "Update", cls: "wrap" },
                { key: "user_ip", label: "IP", cls: "nowrap" },
                { key: "_act", label: "Action", nosort: true, html: function (r, i) { return '<button type="button" class="icon-btn" data-fire="' + esc(r.fire_name) + '" data-posted="' + esc(r.post_date) + '" data-text="' + esc(r.comment_text) + '">Delete</button>'; } }
            ], { search: ["fire_name", "comment_text", "user_ip"], placeholder: "Search fire, text or IP…", sort: "post_date", empty: "No community updates yet." });
            t.addEventListener("click", function (e) {
                var b = e.target.closest("[data-posted]"); if (!b) return;
                if (!window.confirm("Delete this update from the public site?")) return;
                b.disabled = true;
                api("deleteUpdate", { post: { fire: b.getAttribute("data-fire"), text: b.getAttribute("data-text"), posted: b.getAttribute("data-posted") } })
                    .then(function (res) { toast(res.message, !res.ok); if (res.ok) loadUpdates(); })
                    .catch(function (err) { toast(err.message, true); b.disabled = false; });
            });
            mount([t]);
        });
    }

    /* ---------------- admin users (owners) ---------------- */
    function linkBox(res) {
        if (!res.link) return "";
        return '<div class="adm-linkbox"><div class="sub" style="margin:0 0 6px">' +
            (res.emailed ? "We also emailed this link. " : "") + "One-time link, expires in " + esc(res.hours) + " hours. Send it privately (text or email):</div>" +
            '<div class="adm-linkrow"><input class="input" readonly value="' + esc(res.link) + '" aria-label="Set-password link" />' +
            '<button type="button" class="btn btn-dark" data-copy>Copy</button></div></div>';
    }
    function wireCopy(root) {
        root.querySelectorAll("[data-copy]").forEach(function (b) {
            b.addEventListener("click", function () {
                var inp = b.parentNode.querySelector("input");
                inp.select();
                var done = function () { b.textContent = "Copied"; setTimeout(function () { b.textContent = "Copy"; }, 1800); };
                if (navigator.clipboard) navigator.clipboard.writeText(inp.value).then(done, function () { document.execCommand("copy"); done(); });
                else { document.execCommand("copy"); done(); }
            });
        });
    }

    function loadAdmins() {
        return api("admins").then(function (d) {
            var rows = d.rows || [];
            var me = d.me;
            var add = '<div class="panel-card adm-form-card"><h2>Add an admin</h2>' +
                '<div class="sub">They\'ll get a one-time link to choose their own password. Passwords are never emailed.</div>' +
                '<form id="admAdd" class="adm-form" autocomplete="off">' +
                '<label class="field"><span class="field-label">Username</span><input class="input" name="username" required maxlength="40" pattern="[A-Za-z0-9._\\-]{3,40}" autocapitalize="none" spellcheck="false" placeholder="e.g. maria" /></label>' +
                '<label class="field"><span class="field-label">Email <span class="muted">(for the link and password resets)</span></span><input class="input" type="email" name="email" maxlength="190" placeholder="name@example.com" /></label>' +
                '<label class="field"><span class="field-label">Role</span><select class="input" name="role"><option value="admin">Admin: everything except managing admins</option><option value="owner">Owner: can also add and remove admins</option></select></label>' +
                '<button type="submit" class="btn btn-primary">Add admin</button></form><div id="admAddOut"></div></div>';

            var builtIn = '<tr class="is-builtin"><td><b>' + esc(d.builtIn.username) + '</b> <span class="tag neutral">Built-in</span>' + (d.builtIn.username.toLowerCase() === String(me).toLowerCase() ? ' <span class="tag ok">You</span>' : "") +
                '<div class="muted">Web.config account. Always works, even if the database is down.</div></td><td>' + val(d.builtIn.email) + '</td><td><span class="tag ok">Owner</span></td><td><span class="tag ok">Active</span></td><td class="muted">—</td><td class="muted nowrap">Change in Web.config</td></tr>';

            var body = rows.map(function (r) {
                var isMe = String(r.username).toLowerCase() === String(me).toLowerCase();
                var status = truthy(r.disabled) ? '<span class="tag bad">Disabled</span>'
                    : truthy(r.no_password) ? (truthy(r.link_active) ? '<span class="tag wait">Invite sent</span>' : '<span class="tag bad">Link expired</span>')
                    : '<span class="tag ok">Active</span>';
                var role = isMe ? '<span class="tag ok">' + (r.role === "owner" ? "Owner" : "Admin") + "</span>"
                    : '<select class="input input-sm" data-role="' + esc(r.id) + '" aria-label="Role for ' + esc(r.username) + '"><option value="admin"' + (r.role !== "owner" ? " selected" : "") + '>Admin</option><option value="owner"' + (r.role === "owner" ? " selected" : "") + ">Owner</option></select>";
                var acts = isMe ? '<a href="#account" class="icon-btn neutral">My account</a>'
                    : '<button type="button" class="icon-btn neutral" data-act="reset" data-id="' + esc(r.id) + '" data-name="' + esc(r.username) + '">' + (truthy(r.no_password) ? "New link" : "Reset password") + "</button> " +
                      '<button type="button" class="icon-btn neutral" data-act="toggle" data-id="' + esc(r.id) + '" data-name="' + esc(r.username) + '" data-disabled="' + (truthy(r.disabled) ? "1" : "0") + '">' + (truthy(r.disabled) ? "Enable" : "Disable") + "</button> " +
                      '<button type="button" class="icon-btn" data-act="delete" data-id="' + esc(r.id) + '" data-name="' + esc(r.username) + '">Delete</button>';
                return "<tr><td><b>" + esc(r.username) + "</b>" + (isMe ? ' <span class="tag ok">You</span>' : "") +
                    '<div class="muted">Added ' + fmtDate(r.created_at, true) + (r.created_by ? " by " + esc(r.created_by) : "") + "</div></td>" +
                    "<td>" + val(r.email) + "</td><td>" + role + "</td><td>" + status + "</td>" +
                    '<td class="nowrap">' + (r.last_login_at ? fmtDate(r.last_login_at, true) + '<div class="muted">' + esc(r.last_login_ip || "") + "</div>" : '<span class="muted">Never</span>') + "</td>" +
                    '<td class="nowrap">' + acts + "</td></tr>";
            }).join("");

            var tbl = '<div class="panel-card" style="padding:0;overflow:hidden"><div class="table-wrap" style="border:0;border-radius:0"><table class="dt"><thead><tr><th>Username</th><th>Email</th><th>Role</th><th>Status</th><th>Last sign-in</th><th></th></tr></thead><tbody>' +
                builtIn + body + "</tbody></table></div></div>" +
                '<div id="admActOut"></div>' +
                '<p class="adm-help">Resetting a password, changing a role, disabling or deleting an admin signs them out right away. ' +
                "Admins can forget their password and get a reset link at the sign-in page if their account has an email address.</p>";

            mount(['<div class="grid-admins">' + add + '<div class="admins-list">' + tbl + "</div></div>"]);

            var form = $("admAdd");
            form.addEventListener("submit", function (e) {
                e.preventDefault();
                var b = form.querySelector("button"); b.disabled = true; b.textContent = "Adding…";
                var fd = new FormData(form);
                api("adminCreate", { post: { username: fd.get("username"), email: fd.get("email"), role: fd.get("role") } }).then(function (res) {
                    toast(res.message, !res.ok);
                    if (!res.ok) { $("admAddOut").innerHTML = '<p class="form-msg is-err">' + esc(res.message) + "</p>"; return; }
                    var out = '<p class="form-msg is-ok">' + esc(res.message) + "</p>" + linkBox(res);
                    return loadAdmins().then(function () { $("admAddOut").innerHTML = out; wireCopy($("admAddOut")); });
                }).catch(function (err) { toast(err.message, true); })
                  .then(function () { var bb = $("admAdd") && $("admAdd").querySelector("button"); if (bb) { bb.disabled = false; bb.textContent = "Add admin"; } });
            });

            view.querySelector(".admins-list").addEventListener("change", onRole);
            function onRole(e) {
                var sel = e.target.closest("[data-role]"); if (!sel) return;
                var to = sel.value;
                if (to === "owner" && !window.confirm("Make this person an owner? Owners can add, reset and remove other admins.")) { sel.value = "admin"; return; }
                sel.disabled = true;
                api("adminUpdate", { post: { id: sel.getAttribute("data-role"), role: to } }).then(function (res) { toast(res.message, !res.ok); })
                    .catch(function (err) { toast(err.message, true); }).then(function () { loadAdmins(); });
            }

            view.querySelector(".admins-list").addEventListener("click", function (e) {
                var b = e.target.closest("[data-act]"); if (!b) return;
                var id = b.getAttribute("data-id"), name = b.getAttribute("data-name"), act = b.getAttribute("data-act");
                var call, post = { id: id };
                if (act === "reset") {
                    if (!window.confirm("Reset the password for " + name + "?\n\nTheir current password stops working and they're signed out. You'll get a one-time link for them to choose a new one.")) return;
                    call = "adminReset";
                } else if (act === "toggle") {
                    var dis = b.getAttribute("data-disabled") === "1";
                    if (!dis && !window.confirm("Disable " + name + "? They'll be signed out and can't sign in until you enable them again.")) return;
                    call = "adminUpdate"; post.disabled = dis ? "0" : "1";
                } else if (act === "delete") {
                    if (!window.confirm("Delete admin " + name + "? This can't be undone.")) return;
                    call = "adminDelete";
                }
                b.disabled = true;
                api(call, { post: post }).then(function (res) {
                    toast(res.message, !res.ok);
                    var out = res.ok ? '<div class="panel-card" style="margin-top:14px"><p class="form-msg is-ok" style="margin-top:0">' + esc(res.message) + "</p>" + linkBox(res) + "</div>" : "";
                    return loadAdmins().then(function () { if (out) { $("admActOut").innerHTML = out; wireCopy($("admActOut")); } });
                }).catch(function (err) { toast(err.message, true); b.disabled = false; });
            });
        });
    }

    /* ---------------- my account ---------------- */
    function loadAccount() {
        return api("me").then(function (me) {
            var info = '<div class="panel-card"><h2>' + esc(me.username) + ' <span class="tag ' + (me.owner ? "ok" : "neutral") + '">' + (me.owner ? "Owner" : "Admin") + "</span>" + (me.builtIn ? ' <span class="tag neutral">Built-in</span>' : "") + "</h2>" +
                '<div class="sub">' + (me.owner ? "You can manage everything, including other admins." : "You can manage everything except other admin accounts.") + "</div>";
            if (me.builtIn) {
                info += '<p class="adm-help" style="margin:0">This is the built-in account from <code>Web.config</code>. To change its password: clear <code>AdminPasswordHash</code> in Web.config and publish, then open <code>/Admin/Login.aspx</code> to create a new hash.</p>' +
                    '<p class="adm-help">Tip: create a personal owner account under <a href="#admins">Admin users</a> for everyday use, and keep this one as a backup key.</p></div>';
                mount([info]);
                return;
            }
            info += '<form id="accEmail" class="adm-form adm-inline" autocomplete="off"><label class="field"><span class="field-label">Email for password reset links</span>' +
                '<input class="input" type="email" name="email" maxlength="190" value="' + esc(me.email) + '" placeholder="name@example.com" /></label>' +
                '<button type="submit" class="btn btn-dark">Save email</button></form></div>';
            var pw = '<div class="panel-card adm-form-card"><h2>Change password</h2><div class="sub">12 or more characters. Other devices will be signed out.</div>' +
                '<form id="accPw" class="adm-form">' +
                '<input type="text" name="username" value="' + esc(me.username) + '" autocomplete="username" hidden />' +
                '<label class="field"><span class="field-label">Current password</span><input class="input" type="password" name="current" required autocomplete="current-password" maxlength="200" /></label>' +
                '<label class="field"><span class="field-label">New password</span><input class="input" type="password" name="password" required minlength="12" autocomplete="new-password" maxlength="200" /></label>' +
                '<label class="field"><span class="field-label">Repeat new password</span><input class="input" type="password" name="password2" required minlength="12" autocomplete="new-password" maxlength="200" /></label>' +
                '<button type="submit" class="btn btn-primary">Change password</button><p class="form-msg" id="accPwMsg"></p></form></div>';
            mount(['<div class="grid-account">' + info + pw + "</div>"]);

            $("accEmail").addEventListener("submit", function (e) {
                e.preventDefault();
                var b = e.target.querySelector("button"); b.disabled = true;
                api("setMyEmail", { post: { email: new FormData(e.target).get("email") } }).then(function (res) { toast(res.message, !res.ok); })
                    .catch(function (err) { toast(err.message, true); }).then(function () { b.disabled = false; });
            });
            $("accPw").addEventListener("submit", function (e) {
                e.preventDefault();
                var f = e.target, fd = new FormData(f), msg = $("accPwMsg");
                if (fd.get("password") !== fd.get("password2")) { msg.className = "form-msg is-err"; msg.textContent = "The new passwords don't match."; return; }
                var b = f.querySelector("button"); b.disabled = true; b.textContent = "Saving…";
                api("changePassword", { post: { current: fd.get("current"), password: fd.get("password") } }).then(function (res) {
                    msg.className = "form-msg " + (res.ok ? "is-ok" : "is-err"); msg.textContent = res.message;
                    if (res.ok) f.reset();
                }).catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; })
                  .then(function () { b.disabled = false; b.textContent = "Change password"; });
            });
        });
    }

    /* ---------------- community: one group (members + live chat) ---------------- */
    var groupLive = { timer: null, lastId: 0, id: null };
    view.addEventListener("click", function (e) { groupAction(e); }); // one listener; acts only on the group view
    function stopGroupLive() { clearTimeout(groupLive.timer); groupLive.timer = null; }

    function chatLine(m) {
        var flags = truthy(m.deleted) ? '<span class="tag bad">Deleted' + (m.deleted_by ? " by " + esc(m.deleted_by) : "") + "</span>" :
            truthy(m.hidden) ? '<span class="tag wait">Hidden</span>' : "";
        if (Number(m.report_count) > 0) flags += ' <span class="tag wait">' + num(m.report_count) + " report" + (Number(m.report_count) === 1 ? "" : "s") + "</span>";
        var img = cmMedia(m.image_id, m.media_type, 'class="gc-img"');
        var acts = truthy(m.deleted) ? "" :
            (truthy(m.hidden) ? '<button type="button" class="icon-btn neutral" data-gca="cmrestoremessage" data-id="' + esc(m.id) + '">Restore</button> ' : "") +
            '<button type="button" class="icon-btn" data-gca="cmdeletemessage" data-id="' + esc(m.id) + '" data-confirm="Delete this message?">Delete</button>' +
            (truthy(m.banned) ? "" : ' <button type="button" class="icon-btn" data-gca="cmbanuser" data-id="' + esc(m.user_id) + '" data-banned="1" data-confirm="Ban ' + esc(m.display_name) + ' from Community Chat and hide all their messages?">Ban</button>');
        return '<div class="gc-msg' + (truthy(m.deleted) || truthy(m.hidden) ? " is-off" : "") + '" data-mid="' + esc(m.id) + '">' +
            '<div class="gc-head"><b>' + esc(m.display_name || "Neighbor") + '</b> <span class="muted">' + esc(m.email || "") + "</span>" +
            (truthy(m.banned) ? ' <span class="tag bad">Banned</span>' : "") + '<span class="gc-time">' + esc(fmtDate(m.created_at + "Z")) + "</span></div>" +
            img + (m.body ? '<div class="gc-body">' + esc(m.body) + "</div>" : "") +
            '<div class="gc-foot">' + flags + '<span class="spacer"></span>' + acts + "</div></div>";
    }

    function loadGroup() {
        stopGroupLive();
        var id = viewParam;
        if (!id) { location.hash = "#community"; return Promise.resolve(); }
        return api("cmgroup", { query: { id: id } }).then(function (d) {
            if (!d.ok) { mount(['<div class="panel-card"><b>' + esc(d.message) + '</b><div class="sub"><a href="#community">&larr; Back to Community</a></div></div>']); return; }
            var g = d.group, members = d.members || [], msgs = d.messages || [];
            $("viewTitle").textContent = g.name;
            document.title = g.name + " | WildFireCheck admin";
            var active = members.filter(function (m) { return !truthy(m.removed); });
            var head = '<div class="gc-top"><a href="#community" class="gc-back">&larr; Community</a>' +
                '<div><h2 class="gc-title">' + esc(g.name) + (truthy(g.hidden) ? ' <span class="tag wait">Hidden</span>' : "") + '</h2>' +
                '<div class="muted">' + esc(g.place_label || "") + " · " + esc(g.radius_mi) + " mi · organizer " + esc(g.creator) + " (" + esc(g.creator_email) + ") · created " + esc(fmtDate(g.created_at + "Z", true)) +
                ' · <a href="/community/' + esc(g.slug) + '" target="_blank" rel="noopener">public page ↗</a></div>' +
                (g.description ? '<p class="gc-desc">' + esc(g.description) + "</p>" : "") + "</div></div>";
            var kpis = '<div class="kpis">' + kpi("Members", num(active.length), members.length > active.length ? num(members.length - active.length) + " removed" : "") +
                kpi("Messages", num(msgs.filter(function (m) { return !truthy(m.deleted); }).length), "latest 300 shown") +
                kpi("With the app", num(active.filter(function (m) { return Number(m.phones) > 0; }).length), "get phone notifications") +
                kpi("Last active", g.last_message_at ? fmtDate(g.last_message_at + "Z") : "—", "") + "</div>";
            var mt = table("gcmembers", members, [
                { key: "display_name", label: "Member", html: function (r) { return "<b>" + esc(r.display_name || "—") + '</b><div class="muted">' + esc(r.email) + "</div>"; } },
                { key: "role", label: "Role", cls: "nowrap", html: function (r) {
                    return (r.role === "owner" ? '<span class="tag new">Organizer</span>' : '<span class="tag neutral">Member</span>') +
                        (truthy(r.removed) ? ' <span class="tag bad">Removed</span>' : "") + (truthy(r.banned) ? ' <span class="tag bad">Banned</span>' : "");
                } },
                { key: "joined_at", label: "Joined", cls: "nowrap", html: function (r) { return fmtDate(r.joined_at + "Z", true); } },
                { key: "messages", label: "Posts", cls: "num" },
                { key: "last_post_at", label: "Last post", cls: "nowrap", html: function (r) { return r.last_post_at ? fmtDate(r.last_post_at + "Z") : '<span class="muted">—</span>'; } },
                { key: "last_read_at", label: "Last read", cls: "nowrap", html: function (r) { return r.last_read_at ? fmtDate(r.last_read_at + "Z") : '<span class="muted">—</span>'; } },
                { key: "phones", label: "Phone app", cls: "nowrap", sort: function (r) { return Number(r.phones) || 0; }, html: function (r) {
                    var n = Number(r.phones) || 0;
                    var notif = r.notify == null ? "" : truthy(r.notify) ? '<div class="muted">Notifications on</div>' : '<div class="muted">Notifications off</div>';
                    return (n ? '<span class="tag ok">' + n + " phone" + (n === 1 ? "" : "s") + "</span>" : '<span class="muted">—</span>') + notif;
                } },
                { key: "_act", label: "Action", nosort: true, cls: "nowrap", html: function (r) {
                    return truthy(r.banned) ? '<button type="button" class="icon-btn neutral" data-gca="cmbanuser" data-id="' + esc(r.id) + '" data-banned="0">Unban</button>'
                        : '<button type="button" class="icon-btn" data-gca="cmbanuser" data-id="' + esc(r.id) + '" data-banned="1" data-confirm="Ban ' + esc(r.display_name) + ' from Community Chat and hide all their messages?">Ban</button>';
                } }
            ], { search: ["display_name", "email"], placeholder: "Search members…", sort: "joined_at", asc: true, empty: "No members yet." });

            var chat = document.createElement("div");
            chat.className = "panel-card gc-chat";
            chat.innerHTML = '<div class="gc-chat-head"><h2>Group chat</h2><span class="adm-live-pill" id="gcLive"><i></i>Live</span>' +
                '<label class="gc-toggle"><input type="checkbox" id="gcShowOff" checked> Show deleted / hidden</label></div>' +
                '<div class="gc-feed" id="gcFeed">' + (msgs.length ? msgs.map(chatLine).join("") : '<p class="empty">No messages yet.</p>') + "</div>";

            var wrap = document.createElement("div");
            wrap.className = "gc-layout";
            var left = document.createElement("div");
            left.innerHTML = '<h2 style="font-size:1.05rem;margin:0 0 10px">Members</h2>';
            left.appendChild(mt);
            wrap.appendChild(left);
            wrap.appendChild(chat);
            mount([head, kpis, wrap]);

            var feed = $("gcFeed");
            feed.scrollTop = feed.scrollHeight;
            $("gcShowOff").addEventListener("change", function (e) { feed.classList.toggle("hide-off", !e.target.checked); });

            groupLive.id = id;
            groupLive.lastId = msgs.reduce(function (mx, m) { return Math.max(mx, Number(m.id) || 0); }, 0);
            groupLive.timer = setTimeout(pollGroup, 5000);
        });
    }

    // New messages every 5 seconds while this group is open and the tab is visible
    function pollGroup() {
        if (current !== "group" || String(viewParam) !== String(groupLive.id)) return;
        if (document.hidden) { groupLive.timer = setTimeout(pollGroup, 5000); return; }
        api("cmgroup", { query: { id: groupLive.id, after: groupLive.lastId } }).then(function (d) {
            var feed = $("gcFeed"); if (!feed || !d.ok) return;
            var fresh = (d.messages || []).filter(function (m) { return !feed.querySelector('[data-mid="' + m.id + '"]'); });
            if (fresh.length) {
                var atBottom = feed.scrollHeight - feed.scrollTop - feed.clientHeight < 60;
                var empty = feed.querySelector(".empty"); if (empty) empty.remove();
                feed.insertAdjacentHTML("beforeend", fresh.map(chatLine).join(""));
                fresh.forEach(function (m) { groupLive.lastId = Math.max(groupLive.lastId, Number(m.id) || 0); });
                if (atBottom) feed.scrollTop = feed.scrollHeight;
                var pill = $("gcLive"); if (pill) { pill.classList.add("is-new"); setTimeout(function () { pill.classList.remove("is-new"); }, 1500); }
            }
        }).catch(function () { }).then(function () {
            if (current === "group" && String(viewParam) === String(groupLive.id)) groupLive.timer = setTimeout(pollGroup, 5000);
        });
    }

    function groupAction(e) {
        var b = e.target.closest("[data-gca]"); if (!b || current !== "group") return;
        var conf = b.getAttribute("data-confirm");
        if (conf && !window.confirm(conf)) return;
        var post = { id: b.getAttribute("data-id") };
        if (b.hasAttribute("data-banned")) post.banned = b.getAttribute("data-banned");
        b.disabled = true;
        api(b.getAttribute("data-gca"), { post: post }).then(function (res) {
            toast(res.message, !res.ok);
            if (res.ok) loadGroup(); else b.disabled = false;
        }).catch(function (err) { toast(err.message, true); b.disabled = false; });
    }

    /* ---------------- settings (owners) ---------------- */
    function loadSettings() {
        return api("settings").catch(function (e) {
            if (e.message === "auth") throw e;
            mount(['<div class="panel-card settings-card" id="dbCard"><h2>Database connection</h2><div class="empty">Testing the connection…</div></div>' +
                '<div class="panel-card"><b>Couldn\'t load the other settings.</b><div class="sub">' + esc(e.message) + "</div></div>"]);
            testDb();
            return null;
        }).then(function (d) {
            if (!d) return;
            var v = d.values || {}, eff = d.effective || {};
            var field = function (key, label, type, placeholder, help) {
                var x = v[key] || {};
                return '<label class="field"><span class="field-label">' + esc(label) + (x.saved ? ' <span class="tag ok">saved here</span>' : "") + "</span>" +
                    '<input class="input" type="' + type + '" name="' + esc(key) + '" value="' + esc(x.value || "") + '" placeholder="' + esc(x.config ? "Web.config: " + x.config : placeholder) + '" autocomplete="off">' +
                    (help ? '<span class="field-help">' + help + "</span>" : "") + "</label>";
            };
            var select = function (key, label, help) {
                var x = v[key] || {}, cur = x.value || "";
                return '<label class="field"><span class="field-label">' + esc(label) + "</span><select class=\"input\" name=\"" + esc(key) + '">' +
                    '<option value=""' + (cur === "" ? " selected" : "") + ">Use Web.config (" + esc(x.config || "default") + ")</option>" +
                    '<option value="true"' + (cur === "true" ? " selected" : "") + ">Yes</option><option value=\"false\"" + (cur === "false" ? " selected" : "") + ">No</option></select>" +
                    (help ? '<span class="field-help">' + help + "</span>" : "") + "</label>";
            };
            var html = '<div class="panel-card settings-card" id="dbCard"><h2>Database connection</h2><div class="empty">Testing the connection…</div></div>' +
                '<div class="panel-card settings-card"><h2>Email sending</h2>' +
                '<div class="sub">The account WildFireCheck uses to send alerts, verification codes and messages. A value saved here replaces the one in Web.config; leave a field empty to use Web.config. ' +
                "Now sending from <b>" + esc(eff.from) + "</b> (" + esc(eff.fromName) + ") via <b>" + esc(eff.host) + ":" + esc(eff.port) + "</b>.</div>" +
                '<form id="setMail" class="settings-grid" autocomplete="off">' +
                '<fieldset><legend>Sender</legend>' +
                field("Smtp:From", "Send from (email address)", "email", "info@wildfirecheck.com", "The address people see. Your mail server must allow sending from it.") +
                field("Smtp:FromName", "Sender name", "text", "WildFireCheck", "Shown in the inbox. Alerts add &ldquo;Alerts&rdquo; after it.") +
                field("Smtp:Owner", "Notify me at", "email", "info@wildfirecheck.com", "Where new installation requests are sent.") + "</fieldset>" +
                '<fieldset><legend>Mail server (SMTP)</legend>' +
                field("Smtp:Host", "Server", "text", "mail.wildfirecheck.com", "") +
                field("Smtp:Port", "Port", "text", "587", "Usually 587 (STARTTLS) or 465.") +
                select("Smtp:EnableSsl", "Use SSL/TLS", "") +
                field("Smtp:User", "Username", "text", "info@wildfirecheck.com", "Usually the full email address.") +
                '<label class="field"><span class="field-label">Password' + (d.passwordSaved ? ' <span class="tag ok">saved here</span>' : "") + '</span>' +
                '<input class="input" type="password" name="Smtp:Password" value="" placeholder="' + (d.passwordSaved ? "Leave empty to keep the saved password" : d.passwordInConfig ? "Leave empty to keep the Web.config password" : "") + '" autocomplete="new-password">' +
                '<span class="field-help">Stored encrypted. ' + (d.passwordSaved ? '<label class="inline-check"><input type="checkbox" name="clearPassword" value="1"> Remove the saved password (use Web.config)</label>' : "") + "</span></label>" +
                select("Smtp:AllowCertNameMismatch", "Accept the hosting server's certificate name", "Keep &ldquo;Yes&rdquo; on shared hosting where the certificate is issued to the host's name.") + "</fieldset>" +
                '<div class="settings-foot"><button type="submit" class="btn btn-dark">Save settings</button>' +
                '<input class="input" type="email" id="setTestTo" placeholder="Test address" value="' + esc(eff.owner || "") + '">' +
                '<button type="button" class="btn" id="setTest">Send test email</button>' +
                '<span class="form-msg" id="setMsg" role="status"></span></div></form>' +
                (d.lastLog ? '<p class="adm-hint">Last mail log entry: ' + esc(d.lastLog) + "</p>" : "") + "</div>" +
                '<div class="panel-card settings-card" id="botsCard"><h2>Search engines &amp; crawlers</h2><div class="empty">Loading…</div></div>';
            mount([html]);
            testDb();
            loadBots();
            var f = $("setMail"), msg = $("setMsg");
            f.addEventListener("submit", function (e) {
                e.preventDefault();
                var post = {};
                Array.prototype.forEach.call(f.elements, function (el) {
                    if (!el.name) return;
                    if (el.type === "checkbox") { if (el.checked) post[el.name] = el.value; return; }
                    post[el.name] = el.value;
                });
                var b = f.querySelector('button[type="submit"]'); b.disabled = true; b.textContent = "Saving…";
                api("saveSettings", { post: post }).then(function (res) {
                    msg.className = "form-msg " + (res.ok ? "is-ok" : "is-err"); msg.textContent = res.message;
                    if (res.ok) setTimeout(loadSettings, 1500);
                }).catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; })
                  .then(function () { b.disabled = false; b.textContent = "Save settings"; });
            });
            $("setTest").addEventListener("click", function (e) {
                var b = e.currentTarget; b.disabled = true; b.textContent = "Sending…";
                api("testEmail", { post: { to: $("setTestTo").value.trim() } }).then(function (res) {
                    msg.className = "form-msg " + (res.ok ? "is-ok" : "is-err"); msg.textContent = res.message;
                }).catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; })
                  .then(function () { b.disabled = false; b.textContent = "Send test email"; });
            });
        });
    }

    /* ---------------- settings: database connection ---------------- */
    function testDb() {
        var card = $("dbCard");
        if (!card) return;
        var btns = card.querySelectorAll("button"); Array.prototype.forEach.call(btns, function (b) { b.disabled = true; });
        var st = card.querySelector(".db-state"); if (st) st.innerHTML = '<span class="tag neutral">Testing…</span>';
        api("dbstatus").then(function (d) {
            var t = d.target || {};
            var row = function (label, value) { return "<div><dt>" + esc(label) + "</dt><dd>" + value + "</dd></div>"; };
            var head = '<div class="db-head"><h2>Database connection</h2><span class="db-state">' +
                (d.ok ? '<span class="tag ok">Connected</span>' : '<span class="tag bad">Not connected</span>') + "</span></div>";
            var where = d.target ? '<dl class="sd-grid db-grid">' +
                row("Server", '<span class="mono">' + esc(t.server) + ":" + esc(t.port) + "</span>") +
                row("Database", '<span class="mono">' + esc(t.database) + "</span>") +
                row("User", '<span class="mono">' + esc(t.user) + "</span>") +
                row("Secure connection (SSL)", esc(t.ssl)) + "</dl>" : "";
            var body;
            if (d.ok) {
                var slow = (d.openMs + d.queryMs) > 2000;
                body = '<p class="db-msg ' + (slow ? "warn" : "good") + '">' + (slow ? "Connected, but slowly: " : "Connected in ") + num(d.openMs + d.queryMs) + " ms" +
                    (slow ? ". The database server may be busy." : ".") + "</p>" + where +
                    '<dl class="sd-grid db-grid">' +
                    row("MySQL version", esc(d.version || "")) +
                    row("Database clock (UTC)", esc(d.serverUtc || "") + (d.serverUtc && d.webTimeUtc && Math.abs(new Date(d.serverUtc.replace(" ", "T") + "Z") - new Date(d.webTimeUtc.replace(" ", "T") + "Z")) > 120000 ? ' <span class="tag wait" title="Differs from the web server by more than 2 minutes">clock differs</span>' : "")) +
                    row("Open connections", d.threads ? esc(d.threads) + (d.maxConn ? " of " + esc(d.maxConn) + " allowed" : "") : '<span class="muted">not available on this host</span>') +
                    row("Connect / query time", num(d.openMs) + " ms / " + num(d.queryMs) + " ms") + "</dl>" +
                    '<h4 class="sd-h">Main tables</h4><div class="db-tables">' + (d.tables || []).map(function (x) {
                        return '<span class="db-table' + (x.exists ? "" : " missing") + '" title="' + (x.exists ? (x.name === "users_subscribe" ? "Exact count" : "Approximate count from MySQL") : "Not created yet: it is made automatically when that feature is first used") + '">' +
                            '<span class="mono">' + esc(x.name) + "</span> " + (x.exists ? "<b>" + num(x.rows) + "</b>" : '<span class="muted">not created yet</span>') + "</span>";
                    }).join("") + "</div>";
            } else {
                body = '<p class="db-msg bad">' + (d.configured === false ? "" : "The website can't connect to the database" + (d.ms ? " (gave up after " + num(d.ms) + " ms)" : "") + ".") + "</p>" + where +
                    '<div class="db-error"><b>What to check:</b> ' + esc(d.help || d.message || "") + '<div class="muted mono">Error' + (d.code ? " " + esc(d.code) : "") + ": " + esc(d.message || "") + "</div></div>";
            }
            var recent = (d.recent || []).length ? '<h4 class="sd-h">Recent database errors <span class="muted">from App_Data/error_log.txt, newest first</span></h4><ul class="db-recent">' +
                d.recent.map(function (l) { return '<li class="mono">' + esc(l) + "</li>"; }).join("") + "</ul>" : "";
            card.innerHTML = head + body + recent +
                '<div class="settings-foot"><button type="button" class="btn btn-dark" id="dbTest">Test connection</button>' +
                '<button type="button" class="btn" id="dbReset" title="Closes the website\'s open database connections so it starts fresh. Helps after the database server restarted.">Reset connection pool</button>' +
                '<span class="form-msg" id="dbMsg" role="status">Tested ' + esc(new Date().toLocaleTimeString()) + "</span></div>" +
                '<p class="adm-hint">The test opens a new connection with a 10-second limit. The connection details come from Web.config (connectionStrings); the password is never shown.</p>';
            $("dbTest").addEventListener("click", testDb);
            $("dbReset").addEventListener("click", function (e) {
                var b = e.currentTarget; b.disabled = true;
                api("dbResetPool", { post: {} }).then(function (res) { toast(res.message, !res.ok); testDb(); })
                    .catch(function (err) { toast(err.message, true); b.disabled = false; });
            });
        }).catch(function (err) {
            card.innerHTML = '<div class="db-head"><h2>Database connection</h2><span class="tag bad">Test failed</span></div><p class="db-msg bad">' + esc(err.message) + '</p>' +
                '<div class="settings-foot"><button type="button" class="btn btn-dark" id="dbTest">Test again</button></div>';
            $("dbTest").addEventListener("click", testDb);
        });
    }

    /* ---------------- settings: search engines & crawlers ---------------- */
    function loadBots() {
        var card = $("botsCard");
        if (!card) return;
        api("bots").then(function (d) {
            var st = d.stats || {};
            var bots = (d.catalog || []).map(function (b) {
                return '<label class="bot-opt"><input type="checkbox" name="allowed" value="' + esc(b.id) + '"' + (b.allowed ? " checked" : "") + ">" +
                    '<span><b>' + esc(b.label) + "</b>" + (b.visits ? ' <span class="tag ok">' + num(b.visits) + " visits</span>" : "") +
                    '<span class="field-help">' + esc(b.help) + (b.verifiable ? "" : "") + "</span></span></label>";
            }).join("");
            var reasons = (st.reasons || []).map(function (r) { return '<span class="tag neutral">' + esc(r.reason) + " · " + num(r.count) + "</span>"; }).join(" ");
            var rows = (d.recent || []).map(function (h) {
                return "<tr><td>" + fmtDate(h.at) + '</td><td class="mono">' + esc(h.ip) + "</td><td>" + esc(h.reason) + '</td><td class="mono bot-ua" title="' + esc(h.agent) + '">' +
                    (h.agent ? esc(h.agent) : '<span class="muted">(none)</span>') + '</td><td class="mono">' + esc(h.path) + "</td>" +
                    '<td><button type="button" class="btn btn-sm" data-blockip="' + esc(h.ip) + '">Block IP</button></td></tr>';
            }).join("");
            card.innerHTML = '<h2>Search engines &amp; crawlers</h2>' +
                '<div class="sub">Keeps scrapers, SEO tools, AI crawlers and security scanners off the site. Only the search engines you tick may crawl it. ' +
                "Normal visitors and the phone apps are not affected. robots.txt is created from these settings.</div>" +
                '<form id="botsForm" class="settings-grid" autocomplete="off">' +
                '<fieldset class="span-2"><legend>Protection</legend>' +
                '<label class="inline-check bot-main"><input type="checkbox" name="enabled" value="1"' + (d.enabled ? " checked" : "") + "> <b>Block crawlers and scanners</b> " +
                (d.enabled ? '<span class="tag ok">On</span>' : '<span class="tag bad">Off</span>') + "</label></fieldset>" +
                '<fieldset><legend>Allowed to crawl</legend><div class="bot-list">' + bots + "</div></fieldset>" +
                '<fieldset><legend>Rules</legend>' +
                '<label class="inline-check"><input type="checkbox" name="verify" value="1"' + (d.verify ? " checked" : "") + "> Check that Google, Bing, Apple, Yandex and Baidu visits really come from them</label>" +
                '<span class="field-help">Recommended. Blocks scrapers that pretend to be Googlebot (checked with the search engine\'s DNS).</span>' +
                '<label class="inline-check"><input type="checkbox" name="blockEmpty" value="1"' + (d.blockEmpty ? " checked" : "") + "> Block requests with no browser name (user agent)</label>" +
                '<label class="field" style="margin-top:12px"><span class="field-label">Max pages per minute from one visitor</span>' +
                '<input class="input" type="number" min="0" max="10000" name="pagesPerMinute" value="' + esc(d.pagesPerMinute) + '">' +
                '<span class="field-help">Catches scrapers that pretend to be a normal browser: more pages than this in one minute blocks the IP for 15 minutes. 0 = off. People rarely open more than 10.</span></label>' +
                "</fieldset>" +
                '<fieldset><legend>Also block</legend><label class="field"><span class="field-label">One per line</span>' +
                '<textarea class="input mono" name="blockList" rows="6" placeholder="203.0.113.7&#10;198.51.100.0/24&#10;SomeScraperName">' + esc(d.blockList) + "</textarea>" +
                '<span class="field-help">IP addresses, IP ranges (1.2.3.0/24) or words from the browser name (user agent).</span></label></fieldset>' +
                '<fieldset><legend>Always allow</legend><label class="field"><span class="field-label">One per line</span>' +
                '<textarea class="input mono" name="allowList" rows="6" placeholder="Lighthouse&#10;192.0.2.10">' + esc(d.allowList) + "</textarea>" +
                '<span class="field-help">Tools you use yourself, e.g. &ldquo;Lighthouse&rdquo; for Google PageSpeed tests, or your office IP.</span></label></fieldset>' +
                '<div class="settings-foot"><button type="submit" class="btn btn-dark">Save crawler settings</button>' +
                '<a class="btn" href="/robots.txt" target="_blank" rel="noopener">View robots.txt</a>' +
                '<span class="form-msg" id="botsMsg" role="status"></span></div></form>' +
                '<h3 class="bot-h">Blocked since ' + fmtDate(st.since) + ": " + num(st.blocked) + "</h3>" +
                (reasons ? '<div class="bot-reasons">' + reasons + "</div>" : "") +
                (rows ? '<div class="table-wrap"><table class="dt bot-table"><thead><tr><th>Time</th><th>IP</th><th>Reason</th><th>Browser name (user agent)</th><th>Page</th><th></th></tr></thead><tbody>' + rows + "</tbody></table></div>"
                      : '<div class="empty">Nothing blocked yet.</div>') +
                '<p class="adm-hint">The counts start again when the website restarts. Every block is also written to App_Data/security_log.txt.</p>';

            var f = $("botsForm"), msg = $("botsMsg");
            f.addEventListener("submit", function (e) {
                e.preventDefault();
                var allowed = [].slice.call(f.querySelectorAll('input[name="allowed"]:checked')).map(function (x) { return x.value; });
                if (f.elements.enabled.checked && allowed.indexOf("google") < 0 && !confirm("Google isn't ticked. Your site will drop out of Google Search. Save anyway?")) return;
                var post = {
                    enabled: f.elements.enabled.checked ? "1" : "0", verify: f.elements.verify.checked ? "1" : "0", blockEmpty: f.elements.blockEmpty.checked ? "1" : "0",
                    allowed: allowed.join(","), pagesPerMinute: f.elements.pagesPerMinute.value, blockList: f.elements.blockList.value, allowList: f.elements.allowList.value
                };
                var b = f.querySelector('button[type="submit"]'); b.disabled = true; b.textContent = "Saving…";
                api("saveBots", { post: post }).then(function (res) {
                    msg.className = "form-msg " + (res.ok ? "is-ok" : "is-err"); msg.textContent = res.message;
                    if (res.ok) setTimeout(loadBots, 1500);
                }).catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; })
                  .then(function () { b.disabled = false; b.textContent = "Save crawler settings"; });
            });
            card.addEventListener("click", function (e) {
                var b = e.target.closest("[data-blockip]");
                if (!b) return;
                var ip = b.getAttribute("data-blockip");
                b.disabled = true;
                api("blockIp", { post: { ip: ip } }).then(function (res) {
                    msg.className = "form-msg " + (res.ok ? "is-ok" : "is-err"); msg.textContent = res.message;
                    if (res.ok) setTimeout(loadBots, 800); else b.disabled = false;
                }).catch(function (err) { msg.className = "form-msg is-err"; msg.textContent = err.message; b.disabled = false; });
            });
        }).catch(function (err) { card.innerHTML = '<h2>Search engines &amp; crawlers</h2><div class="empty">' + esc(err.message) + "</div>"; });
    }

    /* ---------------- boot ---------------- */
    function boot() {
        window.addEventListener("hashchange", go);
        $("btnRefresh").addEventListener("click", refresh);
        $("admMenu").addEventListener("click", function () { document.body.classList.toggle("adm-nav-open"); });
        document.addEventListener("visibilitychange", function () { if (!document.hidden) refresh(); else clearTimeout(refreshTimer); });
        var rt; window.addEventListener("resize", function () { clearTimeout(rt); rt = setTimeout(function () { if (current === "overview") loadOverview(); }, 250); });
        // keep the live badge fresh on every view
        setInterval(function () { if (!document.hidden && current !== "live" && current !== "overview") api("live").then(function (d) { setLive(d.count); }).catch(function () { }); }, 20000);
        if (current == null && location.hash !== "#live") api("live").then(function (d) { setLive(d.count); }).catch(function () { });
        if (location.hash !== "#requests" && location.hash !== "#overview" && location.hash !== "") api("requests").then(function (d) { setRequestsBadge((d.rows || []).filter(function (r) { return r.status === "New"; }).length); }).catch(function () { });
        go();
    }
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot); else boot();
})();
