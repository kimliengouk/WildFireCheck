/* ==========================================================================
   WildFireCheck — Community chat (community.html)
   Browse groups near you · sign in with an emailed code · create a group on the map
   · join (location check) · live chat (polls every 4s while visible) · organizer tools.
   API: /CommunityApi.ashx (JSON). Everything user-provided is inserted as text, never HTML.
   ========================================================================== */
(function () {
    "use strict";
    var API = "/CommunityApi.ashx";
    var ARCGIS_JS = "https://js.arcgis.com/4.29/";
    var ARCGIS_CSS = "https://js.arcgis.com/4.29/esri/themes/light/main.css";
    var POLL_MS = 4000;

    var $ = function (id) { return document.getElementById(id); };
    var state = {
        me: null, loc: null, groups: [], slug: null, group: null, membership: null,
        lastId: 0, seen: {}, poll: null, pending: null, sending: false
    };

    /* ---------------- utilities ---------------- */
    function esc(s) {
        return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
            return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
        });
    }
    function linkify(text) { // escape first, then turn plain URLs into safe links
        return esc(text).replace(/\bhttps?:\/\/[^\s<]+[^\s<.,;:!?)\]'"]/g, function (u) {
            return '<a href="' + u + '" target="_blank" rel="noopener nofollow ugc">' + u + "</a>";
        });
    }
    function plural(n, one) { return n + " " + one + (n === 1 ? "" : "s"); }
    function ago(iso) {
        if (!iso) return "";
        var s = (Date.now() - new Date(iso).getTime()) / 1000;
        if (s < 60) return "just now";
        if (s < 3600) return Math.floor(s / 60) + " min ago";
        if (s < 86400) return Math.floor(s / 3600) + " h ago";
        return Math.floor(s / 86400) + " d ago";
    }
    function timeOf(iso) { return new Date(iso).toLocaleTimeString([], { hour: "numeric", minute: "2-digit" }); }
    function dayOf(iso) {
        var d = new Date(iso), t = new Date();
        var y = new Date(); y.setDate(t.getDate() - 1);
        if (d.toDateString() === t.toDateString()) return "Today";
        if (d.toDateString() === y.toDateString()) return "Yesterday";
        return d.toLocaleDateString([], { weekday: "short", month: "short", day: "numeric" });
    }
    function load(k) { try { return JSON.parse(localStorage.getItem(k)); } catch (e) { return null; } }
    function save(k, v) { try { localStorage.setItem(k, JSON.stringify(v)); } catch (e) { } }

    var toastTimer;
    function toast(msg, err) {
        var t = $("cmToast"); if (!t) return;
        t.textContent = msg; t.className = "cm-toast show" + (err ? " err" : "");
        clearTimeout(toastTimer); toastTimer = setTimeout(function () { t.className = "cm-toast"; }, 3500);
    }

    function api(action, params, post) {
        var url = API + "?action=" + action, init = { credentials: "same-origin", headers: { "Accept": "application/json" } };
        if (post) {
            init.method = "POST";
            init.headers["X-Requested-With"] = "fetch";
            init.headers["Content-Type"] = "application/x-www-form-urlencoded";
            init.body = new URLSearchParams(params || {}).toString();
        } else if (params) {
            url += "&" + new URLSearchParams(params).toString();
        }
        return fetch(url, init).then(function (r) {
            if (r.status === 429) return { ok: false, message: "You're going a bit fast. Please wait a moment and try again." };
            return r.json().catch(function () { return { ok: false, message: "Unexpected response. Please try again." }; });
        });
    }

    /* ---------------- modals ---------------- */
    var lastFocus;
    function openModal(id) {
        var m = $(id); if (!m) return;
        lastFocus = document.activeElement;
        m.classList.add("is-open"); document.body.classList.add("modal-open");
        var f = m.querySelector("input:not([type=hidden]):not([hidden]), textarea, button");
        if (f) setTimeout(function () { f.focus(); }, 40);
    }
    function closeModal(m) {
        if (typeof m === "string") m = $(m);
        if (!m) return;
        m.classList.remove("is-open");
        if (!document.querySelector(".modal.is-open")) document.body.classList.remove("modal-open");
        if (lastFocus && lastFocus.focus) lastFocus.focus();
    }

    /* ---------------- ArcGIS (lazy) ---------------- */
    var arcgis = null;
    function loadArcGIS() {
        if (arcgis) return arcgis;
        arcgis = new Promise(function (resolve, reject) {
            var css = document.createElement("link"); css.rel = "stylesheet"; css.href = ARCGIS_CSS; document.head.appendChild(css);
            var s = document.createElement("script"); s.src = ARCGIS_JS; s.async = true;
            s.onload = function () {
                if (typeof require !== "function") return reject(new Error("no amd"));
                require(["esri/Map", "esri/views/MapView", "esri/Graphic", "esri/layers/GraphicsLayer", "esri/geometry/Circle"],
                    function (Map, MapView, Graphic, GraphicsLayer, Circle) { resolve({ Map: Map, MapView: MapView, Graphic: Graphic, GraphicsLayer: GraphicsLayer, Circle: Circle }); },
                    reject);
            };
            s.onerror = reject;
            document.head.appendChild(s);
        });
        return arcgis;
    }
    function circleGraphic(A, lat, lon, radius, strong) {
        return new A.Graphic({
            geometry: new A.Circle({ center: [lon, lat], radius: radius, radiusUnit: "miles", geodesic: true }),
            symbol: { type: "simple-fill", color: [238, 90, 43, strong ? 0.18 : 0.1], outline: { color: [212, 70, 26, strong ? 1 : 0.7], width: strong ? 2.5 : 1.5 } }
        });
    }
    function dotGraphic(A, lat, lon) {
        return new A.Graphic({
            geometry: { type: "point", latitude: lat, longitude: lon },
            symbol: { type: "simple-marker", color: [47, 95, 208, 1], size: "13px", outline: { color: [255, 255, 255, 1], width: 3 } }
        });
    }

    /* ---------------- location ---------------- */
    function getLoc() {
        var l = load("wfc.loc");
        return l && isFinite(l.lat) && isFinite(l.lon) ? l : null;
    }
    function setLoc(l) {
        state.loc = l;
        var stored = load("wfc.loc") || {};
        save("wfc.loc", { lat: l.lat, lon: l.lon, zip: l.zip || null, label: l.label || null, ts: Date.now() });
        if (!stored.lat) { /* first location on this browser */ }
        $("cmPlace").textContent = placeText(l);
        $("cmLocBox").hidden = true;
        loadGroups();
    }
    function placeText(l) {
        if (!l) return "your location";
        if (l.label && l.zip) return l.label + " " + l.zip;
        return l.label || (l.zip ? "ZIP " + l.zip : "your location");
    }
    function reverse(lat, lon) {
        return fetch("https://nominatim.openstreetmap.org/reverse?lat=" + lat + "&lon=" + lon + "&format=json&zoom=14&addressdetails=1")
            .then(function (r) { return r.json(); })
            .then(function (d) {
                var a = (d && d.address) || {};
                var city = a.city || a.town || a.village || a.suburb || a.county || null;
                var st = a["ISO3166-2-lvl4"] ? a["ISO3166-2-lvl4"].split("-")[1] : null;
                return { zip: a.postcode ? String(a.postcode).slice(0, 5) : null, label: city ? city + (st ? ", " + st : "") : null, neighborhood: a.neighbourhood || a.suburb || null };
            }).catch(function () { return {}; });
    }
    function locate() {
        var msg = $("cmLocMsg"); msg.className = "cm-msg ok"; msg.textContent = "Finding your location…";
        if (!navigator.geolocation) { msg.className = "cm-msg"; msg.textContent = "Location isn't available. Enter your ZIP code."; return; }
        navigator.geolocation.getCurrentPosition(function (p) {
            var l = { lat: p.coords.latitude, lon: p.coords.longitude };
            msg.textContent = "";
            setLoc(l);
            reverse(l.lat, l.lon).then(function (r) { l.zip = r.zip; l.label = r.label; setLoc(l); });
        }, function () { msg.className = "cm-msg"; msg.textContent = "Couldn't get your location. Enter your ZIP code instead."; }, { timeout: 12000 });
    }
    function zipSearch() {
        var zip = ($("cmZip").value || "").replace(/\D/g, "").slice(0, 5), msg = $("cmLocMsg");
        if (zip.length !== 5) { msg.className = "cm-msg"; msg.textContent = "Enter a 5-digit ZIP code."; return; }
        msg.className = "cm-msg ok"; msg.textContent = "Looking up " + zip + "…";
        fetch("https://nominatim.openstreetmap.org/search?postalcode=" + zip + "&country=USA&format=json&limit=1&addressdetails=1")
            .then(function (r) { return r.json(); })
            .then(function (list) {
                if (!list || !list.length) { msg.className = "cm-msg"; msg.textContent = "ZIP code not found."; return; }
                var a = list[0].address || {}, city = a.city || a.town || a.village || a.suburb || a.county || null;
                var st = a["ISO3166-2-lvl4"] ? a["ISO3166-2-lvl4"].split("-")[1] : null;
                msg.textContent = "";
                setLoc({ lat: parseFloat(list[0].lat), lon: parseFloat(list[0].lon), zip: zip, label: city ? city + (st ? ", " + st : "") : null });
            }).catch(function () { msg.className = "cm-msg"; msg.textContent = "Lookup failed. Please try again."; });
    }
    function askLocation() {
        $("cmLocBox").hidden = false;
        $("cmZip").focus();
    }

    /* ---------------- signed-in user ---------------- */
    function renderMe() {
        var box = $("cmMe");
        if (state.me) {
            box.innerHTML = "Signed in as <b>" + esc(state.me.name || "neighbor") + '</b> <button type="button" class="cm-link" data-cm="signout">Sign out</button>';
        } else {
            box.innerHTML = '<button type="button" class="cm-link" data-cm="signin">Sign in</button>';
        }
    }
    function refreshMe() {
        return api("me").then(function (r) { state.me = r && r.user ? r.user : null; renderMe(); return state.me; });
    }
    // Run fn now if signed in, otherwise after sign-in completes
    function requireSignIn(fn) {
        if (state.me && state.me.name) return fn();
        state.pending = fn;
        resetSignInBox();
        $("cmEmailForm").hidden = false; $("cmCodeForm").hidden = true; $("cmSignInMsg").textContent = "";
        openModal("cmSignIn");
    }

    /* ---------------- browse ---------------- */
    var browseMap = null;
    function loadGroups() {
        var list = $("cmList");
        if (!state.loc) {
            list.innerHTML = '<div class="cm-empty"><b>Where are you?</b>Share your location or enter a ZIP code to see neighborhood groups near you.<br>' +
                '<button type="button" class="btn btn-primary" data-cm="locate">Use my location</button> <button type="button" class="btn" data-cm="change-location">Enter ZIP</button></div>';
            return;
        }
        api("groups", { lat: state.loc.lat, lon: state.loc.lon }).then(function (r) {
            if (!r.ok) { list.innerHTML = '<div class="cm-empty">' + esc(r.message || "Couldn't load groups.") + "</div>"; return; }
            state.groups = r.groups || [];
            renderGroups();
            drawBrowseMap();
        }).catch(function () { list.innerHTML = '<div class="cm-empty">Couldn\'t load groups. Check your connection.</div>'; });
    }
    function groupCard(g) {
        var tag = g.joined ? '<span class="cm-tag joined">Joined</span>' : (g.inside ? '<span class="cm-tag in">Your area</span>' : '<span class="cm-tag out">' + g.distance + " mi away</span>");
        return '<a class="cm-card" href="' + groupUrl(g.slug) + '" data-slug="' + esc(g.slug) + '">' +
            "<h3>" + esc(g.name) + "</h3>" + tag +
            (g.description ? "<p>" + esc(g.description) + "</p>" : "") +
            '<div class="cm-sub"><span>' + esc(g.place || "Neighborhood") + " · " + g.radius + " mi area</span><span>" + plural(g.members, "member") + "</span>" +
            (g.lastMessageAt ? "<span>Active " + ago(g.lastMessageAt) + "</span>" : "<span>No messages yet</span>") + "</div></a>";
    }
    function renderGroups() {
        var list = $("cmList"), gs = state.groups;
        if (!gs.length) {
            list.innerHTML = '<div class="cm-empty"><b>No groups near ' + esc(placeText(state.loc)) + ' yet</b>Be the first: start a group for your street or neighborhood and share the link with neighbors.<br>' +
                '<button type="button" class="btn btn-primary" data-cm="create">Start a group</button></div>';
            return;
        }
        var inside = gs.filter(function (g) { return g.inside || g.joined; }), near = gs.filter(function (g) { return !g.inside && !g.joined; });
        var html = "";
        if (inside.length) html += inside.map(groupCard).join("");
        else html += '<div class="cm-empty" style="padding:20px"><b>No group covers your exact area yet</b>Join one nearby if it fits, or <button type="button" class="cm-link" data-cm="create">start one</button>.</div>';
        if (near.length) html += '<div class="cm-where" style="margin-top:8px"><span class="cm-where-label">Nearby groups</span></div>' + near.map(groupCard).join("");
        list.innerHTML = html;
    }
    function drawBrowseMap() {
        if (!state.loc) return;
        loadArcGIS().then(function (A) {
            if (!browseMap) {
                var layer = new A.GraphicsLayer();
                var view = new A.MapView({ container: "cmBrowseMap", map: new A.Map({ basemap: "topo-vector", layers: [layer] }), center: [state.loc.lon, state.loc.lat], zoom: 11 });
                view.ui.move("zoom", "top-right");
                view.on("click", function (e) {
                    view.hitTest(e).then(function (h) {
                        var hit = (h.results || []).filter(function (x) { return x.graphic && x.graphic.attributes && x.graphic.attributes.slug; })[0];
                        if (hit) openGroup(hit.graphic.attributes.slug, true);
                    });
                });
                browseMap = { view: view, layer: layer };
                $("cmBrowseMapCard").classList.add("map-ready");
            }
            var L = browseMap.layer; L.removeAll();
            state.groups.forEach(function (g) {
                var c = circleGraphic(A, g.lat, g.lon, g.radius, g.inside); c.attributes = { slug: g.slug }; L.add(c);
            });
            L.add(dotGraphic(A, state.loc.lat, state.loc.lon));
            var target = L.graphics.toArray().map(function (g) { return g.geometry; });
            browseMap.view.goTo(target.length > 1 ? target : { center: [state.loc.lon, state.loc.lat], zoom: 12 }).catch(function () { });
        }).catch(function () { $("cmBrowseMapCard").classList.add("map-failed"); });
    }

    /* ---------------- emoji picker ---------------- */
    // A message that is just 1–3 emoji is shown larger, like in phone chat apps
    var EMOJI_ONLY = null;
    try { EMOJI_ONLY = new RegExp("^(?:\\p{Extended_Pictographic}|\\p{Emoji_Modifier}|\\p{Regional_Indicator}|\u200d|\ufe0f|\\s)+$", "u"); } catch (e) { }
    function bigEmoji(text) {
        if (!EMOJI_ONLY || !text || text.length > 40 || !EMOJI_ONLY.test(text)) return false;
        var n = 0;
        if (window.Intl && Intl.Segmenter) { var it = new Intl.Segmenter().segment(text.replace(/\s+/g, "")); for (var x of it) n++; }
        else { try { n = (text.match(new RegExp("\\p{Extended_Pictographic}", "gu")) || []).length; } catch (e) { n = 0; } }
        return n > 0 && n <= 3;
    }

    var EMOJI = [
        { k: "fire", label: "Fire season", icon: "🔥", list: "🔥 🚒 🧑‍🚒 🧯 💨 🌫️ 🌬️ ⚠️ 🚨 🆘 📢 🚁 ✈️ 🏠 🏡 🏘️ 🚗 🛻 🛣️ 🚧 ⛔ 🚫 📍 🗺️ 🧭 ⚡ 🔌 🔦 🔋 📻 📱 💧 🚰 💦 🌲 🌳 😷 🎒 🧳 🐶 🐱 🐴 🐾 ⛺ 🏥 🏫 🕒 ⏳ 📞 📷" },
        { k: "smile", label: "Smileys & people", icon: "😊", list: "😀 😃 😄 😁 😊 🙂 😉 😍 🥰 😘 😅 😂 🤣 😢 😭 😟 😰 😨 😱 😮 😳 😴 🤒 🥵 🥶 🤔 🙄 😐 😬 🤗 🤝 👋 👏 🙌 👍 👎 👌 ✌️ 🤞 🙏 💪 👀 🙋 🙋‍♀️ 🙋‍♂️ 👨‍👩‍👧 👵 👴" },
        { k: "hearts", label: "Hearts & signs", icon: "❤️", list: "❤️ 🧡 💛 💚 💙 💜 🤎 🖤 🤍 💯 ✨ ⭐ 🌟 ✅ ☑️ ✔️ ❌ ❗ ❓ ‼️ 🔴 🟠 🟡 🟢 🔵 ⬆️ ⬇️ ➡️ ⬅️ ↗️ ↘️ 🆗 🆕 🆙 ℹ️ 🔔 📌" },
        { k: "nature", label: "Weather & nature", icon: "🌤️", list: "☀️ 🌤️ ⛅ 🌥️ ☁️ 🌦️ 🌧️ ⛈️ 🌩️ 🌪️ 🌈 🌙 🌡️ 🌊 🏔️ ⛰️ 🌄 🌅 🌵 🌾 🍂 🍁 🌻 🦌 🐎 🐓 🐄 🐐 🐦 🦉 🐝 🦋" },
        { k: "help", label: "Food & help", icon: "☕", list: "☕ 🍕 🍔 🥪 🌮 🍎 🍌 🥤 🧃 🍼 🧊 🍽️ 💊 🩹 🩺 🛏️ 🧺 🧻 🧼 📦 🚚 🚲 🛠️ 🔧 🧰 🔑 💵 ⛽ 🛒" }
    ];
    var RECENT_KEY = "wfc.cmEmojiRecent";
    var emojiTab = null, emojiBuilt = false;

    function emojiRecent() { var r = load(RECENT_KEY); return Array.isArray(r) ? r.slice(0, 24) : []; }
    function emojiButtons(arr) {
        return arr.map(function (e) { return '<button type="button" class="cm-emo" data-emo="' + esc(e) + '">' + e + "</button>"; }).join("");
    }
    function drawEmojiGrid() {
        var pop = $("cmEmoji"); if (!pop) return;
        var recent = emojiRecent();
        if (!emojiTab) emojiTab = recent.length ? "recent" : "fire";
        var tabs = (recent.length ? [{ k: "recent", label: "Recently used", icon: "🕘" }] : []).concat(EMOJI);
        var cur = emojiTab === "recent" ? { label: "Recently used", list: recent } : EMOJI.filter(function (t) { return t.k === emojiTab; })[0];
        var list = Array.isArray(cur.list) ? cur.list : cur.list.split(" ");
        pop.innerHTML =
            '<div class="cm-emo-tabs" role="tablist">' + tabs.map(function (t) {
                return '<button type="button" role="tab" class="cm-emo-tab" data-emo-tab="' + t.k + '" title="' + esc(t.label) + '" aria-label="' + esc(t.label) + '" aria-selected="' + (t.k === emojiTab) + '">' + t.icon + "</button>";
            }).join("") + '<button type="button" class="cm-emo-close" data-emo-close aria-label="Close emoji">&times;</button></div>' +
            '<div class="cm-emo-title">' + esc(cur.label) + "</div>" +
            '<div class="cm-emo-grid">' + emojiButtons(list) + "</div>";
    }
    function toggleEmoji(force) {
        var pop = $("cmEmoji"), btn = document.querySelector(".cm-emoji-btn"); if (!pop || !btn) return;
        var open = typeof force === "boolean" ? force : pop.hidden;
        if (open) { drawEmojiGrid(); wireEmoji(); }
        pop.hidden = !open;
        btn.setAttribute("aria-expanded", String(open));
        btn.classList.toggle("is-on", open);
        if (open) { var first = pop.querySelector(".cm-emo"); if (first && !touchy()) first.focus({ preventScroll: true }); }
    }
    function touchy() { return window.matchMedia && window.matchMedia("(pointer: coarse)").matches; }
    function wireEmoji() {
        var pop = $("cmEmoji"); if (!pop || pop.getAttribute("data-wired")) return;
        pop.setAttribute("data-wired", "1");
        pop.addEventListener("click", function (e) {
            var t = e.target.closest("[data-emo-tab]");
            if (t) { emojiTab = t.getAttribute("data-emo-tab"); drawEmojiGrid(); var b = pop.querySelector('[data-emo-tab="' + emojiTab + '"]'); if (b) b.focus(); return; }
            if (e.target.closest("[data-emo-close]")) { toggleEmoji(false); var eb = document.querySelector(".cm-emoji-btn"); if (eb) eb.focus(); return; }
            var em = e.target.closest("[data-emo]");
            if (em) insertEmoji(em.getAttribute("data-emo"));
        });
        pop.addEventListener("keydown", function (e) {
            if (e.key === "Escape") { e.stopPropagation(); toggleEmoji(false); var eb = document.querySelector(".cm-emoji-btn"); if (eb) eb.focus(); return; }
            var items = Array.prototype.slice.call(pop.querySelectorAll(".cm-emo"));
            var i = items.indexOf(document.activeElement); if (i < 0) return;
            var cols = Math.max(1, Math.round(pop.querySelector(".cm-emo-grid").clientWidth / items[0].offsetWidth));
            var step = { ArrowRight: 1, ArrowLeft: -1, ArrowDown: cols, ArrowUp: -cols }[e.key];
            if (step) { e.preventDefault(); var n = items[Math.max(0, Math.min(items.length - 1, i + step))]; if (n) n.focus(); }
        });
    }
    function insertEmoji(emo) {
        var ta = document.querySelector("#cmPostForm textarea"); if (!ta) return;
        if (ta.value.length + emo.length > 1000) { toast("Your message is at the 1,000 character limit.", true); return; }
        var start = ta.selectionStart == null ? ta.value.length : ta.selectionStart;
        var end = ta.selectionEnd == null ? start : ta.selectionEnd;
        ta.value = ta.value.slice(0, start) + emo + ta.value.slice(end);
        var pos = start + emo.length;
        try { ta.setSelectionRange(pos, pos); } catch (e) { }
        ta.dispatchEvent(new Event("input", { bubbles: true })); // resize + character counter
        var rec = emojiRecent().filter(function (x) { return x !== emo; }); rec.unshift(emo); save(RECENT_KEY, rec.slice(0, 24));
        if (!touchy()) ta.focus(); // on phones, don't pop the keyboard up over the picker
    }
    document.addEventListener("keydown", function (e) { // Esc while typing closes the picker first
        var pop = $("cmEmoji");
        if (e.key === "Escape" && pop && !pop.hidden) { e.stopImmediatePropagation(); toggleEmoji(false); }
    }, true);
    document.addEventListener("click", function (e) {
        var pop = $("cmEmoji");
        // (a tab click redraws the picker, so its target may already be detached: that's still "inside")
        if (pop && !pop.hidden && e.target.isConnected && !e.target.closest("#cmEmoji, .cm-emoji-btn")) toggleEmoji(false);
    });

    /* ---------------- group view ---------------- */
    // Friendly links: /community/canyon-box-park-neighbor (old ?g= and ?group= links still work)
    var SLUG_RX = /^[a-z0-9](?:[a-z0-9-]{0,78}[a-z0-9])?$/;
    function groupUrl(slug) { return "/community/" + encodeURIComponent(slug); }
    function slugFromUrl() {
        var m = location.pathname.match(/^\/community\/([^\/?#]+)\/?$/i);
        var s = m ? decodeURIComponent(m[1]) : (new URLSearchParams(location.search).get("group") || new URLSearchParams(location.search).get("g") || "");
        s = s.toLowerCase();
        return SLUG_RX.test(s) ? s : null;
    }
    function openGroup(slug, push) {
        if (push) history.pushState({ g: slug }, "", groupUrl(slug));
        state.slug = slug; state.lastId = 0; state.seen = {}; state.group = null; state.composeKey = null; state.polls = 0;
        $("cmBrowse").hidden = true; $("cmGroup").hidden = false;
        document.querySelector(".cm-hero").hidden = true;
        $("cmMessages").innerHTML = '<div class="cm-none">Loading…</div>';
        $("cmCompose").innerHTML = "";
        window.scrollTo(0, 0);
        loadGroup().then(function () { if (state.group) { pollNow(true); } });
    }
    function closeGroup(push) {
        stopPoll();
        stopVoice(false);
        renderTyping([]);
        state.slug = null;
        if (push) history.pushState({}, "", "/community.html");
        $("cmGroup").hidden = true; $("cmBrowse").hidden = false;
        document.querySelector(".cm-hero").hidden = false;
        document.title = "Neighborhood Wildfire Community Chat | WildFireCheck";
        loadGroups();
    }
    function loadGroup() {
        return api("group", { g: state.slug }).then(function (r) {
            if (!r.ok) {
                $("cmGName").textContent = "Group not found";
                $("cmGMeta").textContent = ""; $("cmGDesc").textContent = "";
                $("cmMessages").innerHTML = '<div class="cm-none">' + esc(r.message) + '<br><br><a href="/community.html">See groups near you</a></div>';
                return;
            }
            state.group = r.group; state.membership = r.me; state.memberList = r.memberList;
            var g = r.group;
            // old link (?g=xnmx8dze) or a different spelling -> show the friendly address
            if (g.slug && (g.slug !== state.slug || location.pathname !== groupUrl(g.slug))) {
                state.slug = g.slug;
                try { history.replaceState({ g: g.slug }, "", groupUrl(g.slug)); } catch (e) { }
            }
            document.title = g.name + " · Community chat | WildFireCheck";
            $("cmGName").textContent = g.name;
            $("cmGMeta").textContent = (g.place || "Neighborhood") + " · " + g.radius + " mi area · " + plural(g.members, "member");
            $("cmGDesc").textContent = g.description || "";
            $("cmMembersBtn").hidden = !(r.me && r.me.isOwner);
            $("cmLeaveBtn").hidden = !(r.me && r.me.joined && !r.me.isOwner);
            renderNotify();
            // only rebuild the composer when sign-in/membership changed (never wipe a half-typed message)
            var key = JSON.stringify([state.me && state.me.id, r.me && [r.me.joined, r.me.removed, r.me.isOwner]]);
            if (key !== state.composeKey) { state.composeKey = key; renderCompose(); }
        });
    }
    // Bell switch: phone notifications (WildFireCheck app) for new messages in this group, per person
    function renderNotify() {
        var b = $("cmNotifyBtn"), m = state.membership;
        if (!b) return;
        var show = !!(m && m.joined && typeof m.notify === "boolean");
        b.hidden = !show;
        if (!show) return;
        b.textContent = m.notify ? "🔔 Notifications on" : "🔕 Notifications off";
        b.setAttribute("aria-pressed", m.notify ? "true" : "false");
    }
    function renderCompose() {
        stopVoice(false); // the message box is rebuilt: a recording in progress is thrown away
        var box = $("cmCompose"), m = state.membership;
        if (!state.me) {
            box.innerHTML = '<div class="cm-join"><p>Sign in with your email to join the conversation.</p><button type="button" class="btn btn-primary" data-cm="signin-join">Sign in to join</button></div>';
        } else if (m && m.removed) {
            box.innerHTML = '<div class="cm-join"><p>The organizer removed you from this group.</p></div>';
        } else if (!m || !m.joined) {
            box.innerHTML = '<div class="cm-join"><p>Join to post updates. Groups are for neighbors who live in the area.</p><button type="button" class="btn btn-primary" data-cm="join">Join group</button></div>';
        } else {
            box.innerHTML = '<div class="cm-attach-preview" id="cmAttach" hidden></div>' +
                '<div class="cm-emoji-pop" id="cmEmoji" role="dialog" aria-label="Emoji" hidden></div>' +
                '<form id="cmPostForm">' +
                '<label class="cm-photo-btn" title="Add a photo, GIF or video"><input type="file" id="cmFile" accept="image/*,video/mp4,video/quicktime,video/webm,video/*" hidden />' +
                '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 7h3l2-3h6l2 3h3a1 1 0 0 1 1 1v11a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V8a1 1 0 0 1 1-1z"/><circle cx="12" cy="13" r="4"/></svg>' +
                '<span class="sr-only">Add a photo, GIF or video</span></label>' +
                '<button type="button" class="cm-photo-btn cm-emoji-btn" data-cm="emoji" title="Add emoji" aria-label="Add emoji" aria-haspopup="dialog" aria-expanded="false" aria-controls="cmEmoji">' +
                '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="9"/><path d="M8.5 14.5a4.5 4.5 0 0 0 7 0"/><path d="M9 9.5h.01M15 9.5h.01" stroke-width="3"/></svg></button>' +
                '<button type="button" class="cm-photo-btn cm-mic-btn" data-cm="mic" title="Record a voice message" aria-label="Record a voice message">' +
                '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="9" y="3" width="6" height="11" rx="3"/><path d="M5 11a7 7 0 0 0 14 0M12 18v3"/></svg></button>' +
                '<textarea class="input" name="body" maxlength="1000" placeholder="Write an update…" aria-label="Message" rows="1"></textarea>' +
                '<button type="submit" class="btn btn-primary">Send</button></form>' +
                '<div class="cm-rec" id="cmRec" hidden role="status"><span class="cm-rec-dot" aria-hidden="true"></span><b id="cmRecTime">0:00</b><span class="cm-rec-hint">Recording… talk now</span>' +
                '<button type="button" class="cm-photo-btn" data-cm="rec-cancel" title="Throw away" aria-label="Throw away the recording"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3"/></svg></button>' +
                '<button type="button" class="btn btn-primary" data-cm="rec-done">Done</button></div>' +
                '<div class="cm-count" id="cmCount"></div>';
            $("cmFile").addEventListener("change", function (e) { if (e.target.files && e.target.files[0]) attachPhoto(e.target.files[0]); e.target.value = ""; });
            var ta = box.querySelector("textarea");
            ta.addEventListener("paste", function (e) {
                var items = (e.clipboardData && e.clipboardData.items) || [];
                for (var i = 0; i < items.length; i++) if (items[i].type && items[i].type.indexOf("image/") === 0) { e.preventDefault(); attachPhoto(items[i].getAsFile()); return; }
            });
            ta.addEventListener("input", function () {
                ta.style.height = "48px"; ta.style.height = Math.min(160, ta.scrollHeight) + "px";
                var n = ta.value.length; $("cmCount").textContent = n > 800 ? (1000 - n) + " characters left" : "";
                if (ta.value.trim()) sendTyping();
            });
            ta.addEventListener("keydown", function (e) {
                if (e.key === "Enter" && !e.shiftKey && !e.isComposing) { e.preventDefault(); sendMessage(); }
            });
            box.querySelector("form").addEventListener("submit", function (e) { e.preventDefault(); sendMessage(); });
        }
    }
    // "Ann is typing…": tell the server at most every 3 seconds while typing (it forgets after 6 seconds)
    var lastTypingSent = 0;
    function sendTyping() {
        var now = Date.now();
        if (!state.slug || now - lastTypingSent < 3000) return;
        lastTypingSent = now;
        api("typing", { g: state.slug }, true).catch(function () { });
    }
    function renderTyping(names) {
        var el = $("cmTyping"); if (!el) return;
        names = names || [];
        state.someoneTyping = names.length > 0;
        if (!names.length) { el.hidden = true; el.innerHTML = ""; return; }
        var who = names.length === 1 ? esc(names[0]) + " is typing" :
            names.length === 2 ? esc(names[0]) + " and " + esc(names[1]) + " are typing" :
            esc(names[0]) + " and " + (names.length - 1) + " others are typing";
        el.innerHTML = '<span class="cm-typing-dots" aria-hidden="true"><i></i><i></i><i></i></span>' + who + "…";
        el.hidden = false;
    }

    function sendMessage() {
        var ta = document.querySelector("#cmPostForm textarea"); if (!ta || state.sending) return;
        var body = ta.value.trim(), photo = state.attachment;
        if (!body && !photo) return;
        if (photo && photo.busy) { toast("Still preparing your " + (photo.kind || "photo") + "…"); return; }
        state.sending = true;
        var btn = document.querySelector("#cmPostForm button[type=submit]"); btn.disabled = true; btn.textContent = photo ? "Uploading…" : "Send";
        var req;
        if (photo) {
            var fd = new FormData();
            fd.append("g", state.slug); fd.append("body", body); fd.append("image", photo.blob, photo.name || "photo.jpg");
            if (photo.poster) fd.append("poster", photo.poster, "poster.jpg");
            if (photo.kind === "voice") fd.append("kind", "voice");
            req = upload(fd, function (pct) { btn.textContent = pct < 100 ? "Uploading " + pct + "%" : "Saving…"; }, photo.kind === "voice" ? "voice message" : (photo.kind || "photo"));
        } else {
            req = api("post", { g: state.slug, body: body }, true);
        }
        req.then(function (r) {
            if (!r.ok) { toast(r.message || "Couldn't send.", true); if (r.needsSignIn) requireSignIn(function () { }); return; }
            ta.value = ""; ta.style.height = "48px"; $("cmCount").textContent = ""; toggleEmoji(false);
            lastTypingSent = 0;
            clearAttachment();
            pollNow(false, true);
        }).catch(function () { toast("Couldn't send. Check your connection.", true); })
          .then(function () { state.sending = false; btn.disabled = false; btn.textContent = "Send"; ta.focus(); });
    }

    // XHR instead of fetch: shows upload progress (videos can take a while on mobile data)
    function upload(fd, onProgress, kind) {
        return new Promise(function (resolve) {
            var x = new XMLHttpRequest();
            x.open("POST", API + "?action=post");
            x.withCredentials = true;
            x.setRequestHeader("X-Requested-With", "fetch");
            x.setRequestHeader("Accept", "application/json");
            x.upload.onprogress = function (e) { if (e.lengthComputable) onProgress(Math.round(e.loaded / e.total * 100)); };
            x.onload = function () {
                if (x.status === 404 || x.status === 413) return resolve({ ok: false, message: "That " + kind + " is too large to upload." });
                if (x.status === 429) return resolve({ ok: false, message: "You're going a bit fast. Please wait a moment." });
                try { resolve(JSON.parse(x.responseText)); } catch (e) { resolve({ ok: false, message: "Couldn't send. Please try again." }); }
            };
            x.onerror = function () { resolve({ ok: false, message: "Couldn't send. Check your connection." }); };
            x.send(fd);
        });
    }

    /* ---------------- voice messages ---------------- */
    // Recorded as WAV (16 kHz mono, about 2 MB a minute): plays on iPhone, Android and every browser.
    // (Browsers' own recording format, WebM, doesn't play on iPhones.) Up to 3 minutes.
    var VOICE_RATE = 16000, VOICE_MAX = 180, rec = null;
    function startVoice() {
        if (rec) return;
        var AC = window.AudioContext || window.webkitAudioContext;
        if (!AC || !navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { toast("This browser can't record sound. Try Chrome, Edge, Firefox or Safari.", true); return; }
        clearAttachment(); toggleEmoji(false);
        var ctx = new AC(); // made during the click, so Safari lets it play/record
        if (ctx.resume) ctx.resume();
        navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: true, noiseSuppression: true, autoGainControl: true } }).then(function (stream) {
            var src = ctx.createMediaStreamSource(stream), proc = ctx.createScriptProcessor(4096, 1, 1), chunks = [];
            proc.onaudioprocess = function (e) { chunks.push(new Float32Array(e.inputBuffer.getChannelData(0))); };
            src.connect(proc); proc.connect(ctx.destination); // must be connected to run; it outputs silence
            rec = { ctx: ctx, stream: stream, src: src, proc: proc, chunks: chunks, started: Date.now() };
            rec.timer = setInterval(function () {
                var sec = (Date.now() - rec.started) / 1000;
                $("cmRecTime").textContent = fmtDuration(Math.floor(sec));
                if (sec >= VOICE_MAX - 10) $("cmRec").querySelector(".cm-rec-hint").textContent = Math.max(0, Math.ceil(VOICE_MAX - sec)) + "s left";
                if (sec >= VOICE_MAX) stopVoice(true);
            }, 250);
            $("cmPostForm").hidden = true; $("cmRec").hidden = false;
            $("cmRecTime").textContent = "0:00"; $("cmRec").querySelector(".cm-rec-hint").textContent = "Recording… talk now";
        }).catch(function (err) {
            try { ctx.close(); } catch (e) { }
            toast(err && (err.name === "NotAllowedError" || err.name === "SecurityError")
                ? "Allow the microphone for this site (click the lock or settings icon next to the address) to send voice messages."
                : "The microphone couldn't be started. Check that one is connected and not used by another app.", true);
        });
    }
    function stopVoice(keep) {
        if (!rec) return;
        var r = rec; rec = null;
        clearInterval(r.timer);
        try { r.src.disconnect(); r.proc.disconnect(); } catch (e) { }
        r.stream.getTracks().forEach(function (t) { t.stop(); });
        var rate = r.ctx.sampleRate;
        try { r.ctx.close(); } catch (e) { }
        var form = $("cmPostForm"), bar = $("cmRec");
        if (form) form.hidden = false; if (bar) bar.hidden = true;
        if (!keep) return;
        var total = 0; r.chunks.forEach(function (c) { total += c.length; });
        var seconds = total / rate;
        if (seconds < 0.7) { toast("That was too short. Talk a little longer before pressing Done.", true); return; }
        var blob = encodeWav(r.chunks, total, rate, VOICE_RATE), url = URL.createObjectURL(blob);
        state.attachment = { blob: blob, name: "voice.wav", url: url, kind: "voice" };
        var box = $("cmAttach"); box.hidden = false;
        box.innerHTML = '<div class="cm-attach-chip cm-attach-voice"><span class="cm-attach-vid" aria-hidden="true">🎤</span><audio controls src="' + url + '"></audio>' +
            "<span>Voice message · " + fmtDuration(Math.round(seconds)) + "</span>" +
            '<button type="button" class="cm-attach-x" data-cm="unattach" aria-label="Remove voice message">&times;</button></div>';
        var ta = document.querySelector("#cmPostForm textarea"); if (ta) { ta.placeholder = "Add a caption (optional)…"; ta.focus(); }
    }
    // Float32 chunks at the microphone's rate → 16-bit mono WAV at 16 kHz (averaging when shrinking avoids a harsh sound)
    function encodeWav(chunks, total, inRate, outRate) {
        var all = new Float32Array(total), o = 0;
        chunks.forEach(function (c) { all.set(c, o); o += c.length; });
        var ratio = inRate / outRate, n = Math.floor(total / ratio), pcm = new Int16Array(n);
        for (var i = 0; i < n; i++) {
            var a = Math.floor(i * ratio), b = Math.min(total, Math.max(a + 1, Math.floor((i + 1) * ratio))), sum = 0;
            for (var j = a; j < b; j++) sum += all[j];
            var v = Math.max(-1, Math.min(1, sum / (b - a)));
            pcm[i] = v < 0 ? v * 0x8000 : v * 0x7FFF;
        }
        var buf = new ArrayBuffer(44 + pcm.length * 2), d = new DataView(buf);
        var str = function (at, t) { for (var k = 0; k < t.length; k++) d.setUint8(at + k, t.charCodeAt(k)); };
        str(0, "RIFF"); d.setUint32(4, 36 + pcm.length * 2, true); str(8, "WAVE");
        str(12, "fmt "); d.setUint32(16, 16, true); d.setUint16(20, 1, true); d.setUint16(22, 1, true);
        d.setUint32(24, outRate, true); d.setUint32(28, outRate * 2, true); d.setUint16(32, 2, true); d.setUint16(34, 16, true);
        str(36, "data"); d.setUint32(40, pcm.length * 2, true);
        new Int16Array(buf, 44).set(pcm);
        return new Blob([buf], { type: "audio/wav" });
    }

    /* ---------------- GIFs and videos ---------------- */
    var MAX_VIDEO = 50 * 1024 * 1024, MAX_GIF = 10 * 1024 * 1024, MAX_VIDEO_SECONDS = 180;
    function isVideoFile(file) { return /^video\//.test(file.type || "") || /\.(mp4|m4v|mov|webm)$/i.test(file.name || ""); }
    function isGifFile(file) { return file.type === "image/gif" || /\.gif$/i.test(file.name || ""); }
    // First frame as a JPEG preview (also tells us the length). Resolves {poster|null, seconds|null}.
    function videoPreview(file) {
        return new Promise(function (resolve) {
            var url = URL.createObjectURL(file), v = document.createElement("video"), done = false;
            var finish = function (poster) { if (done) return; done = true; var sec = isFinite(v.duration) ? v.duration : null; URL.revokeObjectURL(url); v.removeAttribute("src"); v.load(); resolve({ poster: poster, seconds: sec }); };
            v.muted = true; v.playsInline = true; v.preload = "auto";
            v.onloadedmetadata = function () { try { v.currentTime = Math.min(0.5, (v.duration || 1) / 2); } catch (e) { finish(null); } };
            v.onseeked = function () {
                try {
                    var w = v.videoWidth, h = v.videoHeight; if (!w || !h) return finish(null);
                    var scale = Math.min(1, 960 / Math.max(w, h)), c = document.createElement("canvas");
                    c.width = Math.round(w * scale); c.height = Math.round(h * scale);
                    c.getContext("2d").drawImage(v, 0, 0, c.width, c.height);
                    c.toBlob(function (b) { finish(b); }, "image/jpeg", 0.8);
                } catch (e) { finish(null); }
            };
            v.onerror = function () { finish(null); }; // e.g. HEVC video in a browser that can't play it: send without a preview
            setTimeout(function () { finish(null); }, 8000);
            v.src = url;
        });
    }
    function attachMedia(file, kind) {
        var max = kind === "video" ? MAX_VIDEO : MAX_GIF;
        if (file.size > max) { toast("That " + kind + " is too large. Please choose one under " + (kind === "video" ? "50" : "10") + " MB.", true); return; }
        clearAttachment();
        var box = $("cmAttach"); box.hidden = false;
        box.innerHTML = '<div class="cm-attach-chip"><span class="cm-attach-spin"></span>Preparing ' + kind + "…</div>";
        state.attachment = { busy: true, kind: kind };
        var ready = kind === "video" ? videoPreview(file) : Promise.resolve({ poster: null, seconds: null });
        ready.then(function (p) {
            if (kind === "video" && p.seconds && p.seconds > MAX_VIDEO_SECONDS + 0.5) { clearAttachment(); toast("Videos can be up to 3 minutes long.", true); return; }
            var shown = kind === "gif" ? file : p.poster;
            var url = shown ? URL.createObjectURL(shown) : null;
            state.attachment = { blob: file, name: file.name || (kind === "gif" ? "animation.gif" : "video.mp4"), poster: p.poster, url: url, kind: kind };
            var size = file.size > 1048576 ? (file.size / 1048576).toFixed(1) + " MB" : Math.round(file.size / 1024) + " KB";
            box.innerHTML = '<div class="cm-attach-chip">' + (url ? '<img src="' + url + '" alt="Selected ' + kind + '" />' : '<span class="cm-attach-vid" aria-hidden="true">▶</span>') +
                "<span>" + (kind === "video" ? "Video" : "GIF") + " ready · " + size + (p.seconds ? " · " + fmtDuration(p.seconds) : "") + "</span>" +
                '<button type="button" class="cm-attach-x" data-cm="unattach" aria-label="Remove ' + kind + '">&times;</button></div>';
            var ta = document.querySelector("#cmPostForm textarea"); if (ta) { ta.placeholder = "Add a caption (optional)…"; ta.focus(); }
        });
    }
    function fmtDuration(sec) { sec = Math.round(sec); return Math.floor(sec / 60) + ":" + ("0" + (sec % 60)).slice(-2); }

    /* ---------------- photos ---------------- */
    var MAX_SIDE = 1600, MAX_ORIGINAL = 30 * 1024 * 1024;
    function decodeImage(file) {
        if (window.createImageBitmap) {
            return createImageBitmap(file, { imageOrientation: "from-image" }).catch(function () { return createImageBitmap(file); });
        }
        return new Promise(function (resolve, reject) {
            var url = URL.createObjectURL(file), img = new Image();
            img.onload = function () { URL.revokeObjectURL(url); resolve(img); };
            img.onerror = function () { URL.revokeObjectURL(url); reject(new Error("decode")); };
            img.src = url;
        });
    }
    // Shrinks and re-encodes on the device: small uploads on mobile data, and EXIF/GPS location is removed
    function preparePhoto(file) {
        return decodeImage(file).then(function (img) {
            var w = img.width, h = img.height, scale = Math.min(1, MAX_SIDE / Math.max(w, h));
            var cw = Math.max(1, Math.round(w * scale)), ch = Math.max(1, Math.round(h * scale));
            var canvas = document.createElement("canvas"); canvas.width = cw; canvas.height = ch;
            var ctx = canvas.getContext("2d");
            ctx.fillStyle = "#fff"; ctx.fillRect(0, 0, cw, ch);
            ctx.drawImage(img, 0, 0, cw, ch);
            if (img.close) img.close();
            return new Promise(function (resolve, reject) {
                canvas.toBlob(function (b) { b ? resolve({ blob: b, w: cw, h: ch }) : reject(new Error("encode")); }, "image/jpeg", 0.82);
            });
        });
    }
    function attachPhoto(file) {
        if (!file) return;
        if (isVideoFile(file)) return attachMedia(file, "video");
        if (isGifFile(file)) return attachMedia(file, "gif"); // sent as is, so it keeps moving (a still GIF becomes a photo on the server)
        if (!/^image\//.test(file.type || "") && !/\.(jpe?g|png|gif|webp|heic|heif)$/i.test(file.name || "")) { toast("Please choose a photo (JPG, PNG, GIF or WebP).", true); return; }
        if (file.size > MAX_ORIGINAL) { toast("That photo is too large. Please choose a smaller one.", true); return; }
        clearAttachment();
        var box = $("cmAttach"); box.hidden = false;
        box.innerHTML = '<div class="cm-attach-chip"><span class="cm-attach-spin"></span>Preparing photo…</div>';
        state.attachment = { busy: true };
        preparePhoto(file).then(function (p) {
            if (p.blob.size > 3.5 * 1024 * 1024) throw new Error("big");
            var url = URL.createObjectURL(p.blob);
            state.attachment = { blob: p.blob, url: url };
            box.innerHTML = '<div class="cm-attach-chip"><img src="' + url + '" alt="Selected photo" /><span>Photo ready · ' + Math.round(p.blob.size / 1024) + ' KB</span>' +
                '<button type="button" class="cm-attach-x" data-cm="unattach" aria-label="Remove photo">&times;</button></div>';
            var ta = document.querySelector("#cmPostForm textarea"); if (ta) { ta.placeholder = "Add a caption (optional)…"; ta.focus(); }
        }).catch(function () {
            clearAttachment();
            toast("That photo couldn't be opened here. Try a JPG or PNG (on iPhone, choose \"Most Compatible\" in Camera settings).", true);
        });
    }
    function clearAttachment() {
        if (state.attachment && state.attachment.url) URL.revokeObjectURL(state.attachment.url);
        state.attachment = null;
        var box = $("cmAttach"); if (box) { box.hidden = true; box.innerHTML = ""; }
        var ta = document.querySelector("#cmPostForm textarea"); if (ta) ta.placeholder = "Write an update…";
    }
    function openPhoto(src, alt) {
        var m = $("cmPhotoModal");
        if (!m) {
            m = document.createElement("div"); m.id = "cmPhotoModal"; m.className = "modal cm-lightbox"; m.setAttribute("role", "dialog"); m.setAttribute("aria-modal", "true"); m.setAttribute("aria-label", "Photo");
            m.innerHTML = '<button type="button" class="modal-close" data-cm="close" aria-label="Close"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12"/></svg></button><img id="cmPhotoImg" alt="" />';
            document.querySelector("main").appendChild(m);
        }
        var img = $("cmPhotoImg"); img.src = src; img.alt = alt || "Photo";
        openModal("cmPhotoModal");
    }
    function joinGroup() {
        requireSignIn(function () {
            var loc = state.loc || getLoc();
            if (!loc) {
                toast("Share your location or enter your ZIP first, so we can check you're in this neighborhood.", true);
                closeGroup(true); askLocation(); return;
            }
            api("join", { g: state.slug, lat: loc.lat, lon: loc.lon }, true).then(function (r) {
                if (!r.ok) { toast(r.message, true); return; }
                toast("Welcome to the group!");
                loadGroup();
            });
        });
    }

    // Messages
    function msgEl(m, prevDay) {
        var frag = document.createDocumentFragment();
        var day = dayOf(m.at);
        if (day !== prevDay) { var d = document.createElement("div"); d.className = "cm-day"; d.textContent = day; frag.appendChild(d); }
        var row = document.createElement("div");
        row.className = "cm-msg-row" + (m.mine ? " mine" : "");
        row.setAttribute("data-id", m.id);
        row.innerHTML = '<div class="cm-who"><b>' + esc(m.mine ? "You" : m.name) + '</b><time title="' + esc(new Date(m.at).toLocaleString()) + '">' + esc(timeOf(m.at)) + "</time></div>" +
            mediaHtml(m) +
            (m.body ? '<div class="cm-bubble' + (bigEmoji(m.body) ? " is-emoji" : "") + '">' + linkify(m.body) + "</div>" : "") +
            '<div class="cm-tools">' + (m.canDelete ? '<button type="button" data-cm="del" data-id="' + m.id + '">Delete</button>' : "") +
            (!m.mine && state.me ? '<button type="button" data-cm="report" data-id="' + m.id + '">Report</button>' : "") +
            (state.membership && state.membership.isOwner && !m.mine && m.userId ? '<button type="button" data-cm="remove-user" data-user="' + m.userId + '" data-name="' + esc(m.name) + '">Remove person</button>' : "") +
            "</div>";
        frag.appendChild(row);
        frag.lastDay = day;
        return frag;
    }
    function mediaHtml(m) {
        var im = m.image; if (!im) return "";
        var who = m.mine ? "you" : m.name, w = Math.min(480, im.w || 480), h = im.w ? Math.round(w * im.h / im.w) : Math.round(w * 9 / 16);
        var size = ' width="' + w + '" height="' + h + '"';
        if (im.kind === "voice") {
            // Voice message from the phone app
            return '<div class="cm-voice"><span class="cm-voice-ic" aria-hidden="true">🎤</span><audio controls preload="none" src="' + esc(im.full) + '" aria-label="' + esc("Voice message from " + who) + '"></audio>' +
                (im.seconds ? '<span class="cm-voice-len">' + fmtDuration(im.seconds) + "</span>" : "") + "</div>";
        }
        if (im.kind === "video") {
            // preload="none": nothing downloads until the person presses play
            return '<div class="cm-photo cm-video"><video controls playsinline preload="none" poster="' + esc(im.thumb) + '"' + size + ' src="' + esc(im.full) + '" aria-label="' + esc("Video from " + who) + '"></video></div>';
        }
        var src = im.kind === "gif" ? im.full : im.thumb;
        return '<a class="cm-photo' + (im.kind === "gif" ? " cm-gif" : "") + '" href="' + esc(im.full) + '" data-cm="photo" data-alt="' + esc((im.kind === "gif" ? "GIF" : "Photo") + " from " + who) + '">' +
            '<img src="' + esc(src) + '" loading="lazy" alt="' + esc((im.kind === "gif" ? "GIF" : "Photo") + " from " + who) + '"' + size + " />" +
            (im.kind === "gif" ? '<span class="cm-gif-tag" aria-hidden="true">GIF</span>' : "") + "</a>";
    }
    var lastDay = null;
    function addMessages(list, forceScroll) {
        var box = $("cmMessages");
        var nearBottom = box.scrollHeight - box.scrollTop - box.clientHeight < 80;
        if (state.lastId === 0) { box.innerHTML = ""; lastDay = null; }
        var added = 0;
        list.forEach(function (m) {
            if (state.seen[m.id]) return;
            state.seen[m.id] = true;
            var f = msgEl(m, lastDay); lastDay = f.lastDay;
            box.appendChild(f); added++;
            if (m.id > state.lastId) state.lastId = m.id;
        });
        if (state.lastId === 0 && !box.children.length) box.innerHTML = '<div class="cm-none">No messages yet. Say hello to your neighbors 👋</div>';
        if (added && (nearBottom || forceScroll)) box.scrollTop = box.scrollHeight;
        if (added && box.querySelector(".cm-none")) { var n = box.querySelector(".cm-none"); n.parentNode.removeChild(n); }
    }
    function removeMessages(ids) {
        (ids || []).forEach(function (id) {
            var el = document.querySelector('.cm-msg-row[data-id="' + id + '"]');
            if (el) el.parentNode.removeChild(el);
        });
    }
    function pollNow(first, forceScroll) {
        if (!state.slug) return;
        clearTimeout(state.poll);
        api("messages", { g: state.slug, after: state.lastId }).then(function (r) {
            if (r.ok) {
                if (first) state.lastId = 0;
                addMessages(r.messages || [], first || forceScroll);
                removeMessages(r.removed);
                renderTyping(r.typing);
            }
        }).catch(function () { }).then(function () { schedulePoll(); });
    }
    function schedulePoll() {
        clearTimeout(state.poll);
        if (!state.slug || document.hidden) return;
        state.poll = setTimeout(function () {
            // refresh header/membership about once a minute (member count, removals, organizer list)
            state.polls = (state.polls || 0) + 1;
            if (state.polls % 15 === 0) loadGroup();
            pollNow(false);
        }, state.someoneTyping ? 2000 : POLL_MS); // check faster while someone is typing
    }
    function stopPoll() { clearTimeout(state.poll); state.poll = null; }

    function showMembers() {
        // always fetch a fresh list (people may have joined since the chat opened)
        loadGroup().then(renderMembers);
    }
    function renderMembers() {
        var list = state.memberList || [];
        var html = '<ul class="cm-members">' + list.map(function (u) {
            return "<li><span><b>" + esc(u.name) + "</b>" + (u.role === "owner" ? " · organizer" : "") + "</span>" +
                (u.role === "owner" ? "" : '<button type="button" class="icon-btn" data-cm="remove-user" data-user="' + u.id + '" data-name="' + esc(u.name) + '">Remove</button>') + "</li>";
        }).join("") + "</ul>";
        var m = $("cmMembersModal");
        if (!m) {
            m = document.createElement("div"); m.id = "cmMembersModal"; m.className = "modal"; m.setAttribute("role", "dialog"); m.setAttribute("aria-modal", "true");
            m.innerHTML = '<div class="modal-box"><button type="button" class="modal-close" data-cm="close" aria-label="Close"><svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><path d="M18 6 6 18M6 6l12 12"/></svg></button>' +
                '<div class="modal-head"><h3>Members</h3><p>As organizer you can remove people who break the group rules.</p></div><div class="modal-body" id="cmMembersBody"></div></div>';
            document.querySelector("main").appendChild(m);
        }
        $("cmMembersBody").innerHTML = html;
        openModal("cmMembersModal");
    }

    /* ---------------- create group ---------------- */
    var createMap = null;
    function openCreate() {
        requireSignIn(function () {
            var f = $("cmCreateForm"); $("cmCreateMsg").textContent = "";
            var loc = state.loc || getLoc();
            openModal("cmCreate");
            if (loc && !f.elements.lat.value) setCreateCenter(loc.lat, loc.lon, loc.label);
            loadArcGIS().then(function (A) {
                if (!createMap) {
                    var layer = new A.GraphicsLayer();
                    var start = loc ? [loc.lon, loc.lat] : [-117.81, 33.89];
                    var view = new A.MapView({ container: "cmCreateMap", map: new A.Map({ basemap: "topo-vector", layers: [layer] }), center: start, zoom: 12 });
                    view.ui.move("zoom", "top-right");
                    view.on("click", function (e) { setCreateCenter(e.mapPoint.latitude, e.mapPoint.longitude, null, true); });
                    createMap = { A: A, view: view, layer: layer };
                    $("cmCreateMapCard").classList.add("map-ready");
                }
                drawCreate();
            }).catch(function () { $("cmCreateMapCard").classList.add("map-failed"); });
        });
    }
    function setCreateCenter(lat, lon, label, lookup) {
        var f = $("cmCreateForm");
        f.elements.lat.value = lat.toFixed(5); f.elements.lon.value = lon.toFixed(5);
        if (label && !f.elements.place.value) f.elements.place.value = label;
        if (lookup) reverse(lat, lon).then(function (r) {
            var name = r.neighborhood && r.label ? r.neighborhood + ", " + r.label.split(",").pop().trim() : r.label;
            if (name) f.elements.place.value = name;
        });
        drawCreate();
    }
    function drawCreate() {
        if (!createMap) return;
        var f = $("cmCreateForm"), lat = parseFloat(f.elements.lat.value), lon = parseFloat(f.elements.lon.value), r = parseFloat(f.elements.radius.value);
        createMap.layer.removeAll();
        if (!isFinite(lat)) return;
        var c = circleGraphic(createMap.A, lat, lon, r, true);
        createMap.layer.add(c);
        createMap.layer.add(dotGraphic(createMap.A, lat, lon));
        createMap.view.goTo(c.geometry.extent.expand(1.3)).catch(function () { });
    }
    function submitCreate(e) {
        e.preventDefault();
        var f = e.target, msg = $("cmCreateMsg");
        if ((f.elements.name.value || "").trim().length < 3) { msg.textContent = "Give the group a name (at least 3 characters)."; f.elements.name.focus(); return; }
        if (!f.elements.lat.value) { msg.textContent = "Tap the map to set the neighborhood's centre."; return; }
        var btn = f.querySelector('button[type="submit"]'); btn.disabled = true; btn.textContent = "Creating…";
        api("creategroup", Object.fromEntries(new FormData(f).entries()), true).then(function (r) {
            if (!r.ok) { msg.textContent = r.message || "Couldn't create the group."; return; }
            closeModal("cmCreate"); f.reset(); $("cmRadiusOut").textContent = "2 mi";
            toast("Group created! Share the link with your neighbors.");
            openGroup(r.slug, true);
        }).catch(function () { msg.textContent = "Couldn't create the group. Check your connection."; })
          .then(function () { btn.disabled = false; btn.textContent = "Create group"; });
    }

    /* ---------------- sign-in flow ---------------- */
    var signInEmail = "";
    function submitEmail(e) {
        e.preventDefault();
        var email = (e.target.elements.email.value || "").trim(), msg = $("cmSignInMsg");
        if (!/^[^@\s]+@[^@\s]+\.[^@\s]{2,}$/.test(email)) { msg.className = "cm-msg"; msg.textContent = "Enter a valid email address."; return; }
        var btn = e.target.querySelector("button"); btn.disabled = true;
        api("requestcode", { email: email, g: state.slug || "" }, true).then(function (r) {
            msg.className = r.ok ? "cm-msg ok" : "cm-msg"; msg.textContent = r.message || "";
            if (r.ok) { signInEmail = email; $("cmEmailForm").hidden = true; $("cmCodeForm").hidden = false; $("cmCodeForm").elements.code.focus(); }
        }).catch(function () { msg.className = "cm-msg"; msg.textContent = "Couldn't send the code. Try again."; })
          .then(function () { btn.disabled = false; });
    }
    function submitCode(e) {
        e.preventDefault();
        var f = e.target, msg = $("cmSignInMsg");
        var btn = f.querySelector('button[type="submit"]'); btn.disabled = true;
        api("verifycode", { email: signInEmail, code: f.elements.code.value.trim(), name: f.elements.name.value.trim() }, true).then(function (r) {
            if (r.needsName) { $("cmNameField").hidden = false; f.elements.name.focus(); msg.className = "cm-msg ok"; msg.textContent = "Code accepted. Choose the name neighbors will see."; return; }
            if (!r.ok) { msg.className = "cm-msg"; msg.textContent = r.message; return; }
            state.me = r.user; renderMe();
            closeModal("cmSignIn"); f.reset(); $("cmNameField").hidden = true; resetSignInBox();
            toast("Signed in as " + r.user.name);
            var p = state.pending; state.pending = null;
            if (state.slug) loadGroup().then(function () { if (p) p(); }); else if (p) p();
        }).catch(function () { msg.className = "cm-msg"; msg.textContent = "Something went wrong. Try again."; })
          .then(function () { btn.disabled = false; });
    }

    // "Sign me in" button in the email: community.html#signin=123456&e=kim%40example.com&g=oak-street
    // Opens a confirmation with everything filled in; one click on "Sign in" finishes (new people also choose a name).
    function signInFromLink() {
        var h = location.hash || "";
        if (h.indexOf("#signin=") !== 0) return null;
        var p = {};
        h.slice(1).split("&").forEach(function (kv) { var i = kv.indexOf("="); if (i > 0) p[kv.slice(0, i)] = decodeURIComponent(kv.slice(i + 1).replace(/\+/g, " ")); });
        try { history.replaceState(null, "", location.pathname + (p.g ? "?g=" + encodeURIComponent(p.g) : "")); } catch (e) { } // remove the code from the address bar
        if (!/^\d{6}$/.test(p.signin || "") || !p.e) return null;
        return { code: p.signin, email: p.e, slug: /^[a-z0-9][a-z0-9-]{1,79}$/.test(p.g || "") ? p.g : null };
    }
    function confirmSignIn(link) {
        if (state.me && state.me.name) { toast("You're already signed in as " + state.me.name + "."); return; }
        signInEmail = link.email;
        var f = $("cmCodeForm");
        $("cmEmailForm").hidden = true; f.hidden = false;
        f.elements.code.value = link.code;
        f.elements.code.closest(".field").hidden = true;
        $("cmSignInTitle").textContent = "Confirm sign-in";
        document.querySelector("#cmSignIn .modal-head p").textContent = "Sign in to Community Chat as " + link.email + "?";
        var msg = $("cmSignInMsg"); msg.className = "cm-msg"; msg.textContent = "";
        openModal("cmSignIn");
        f.querySelector('button[type="submit"]').focus();
    }
    function resetSignInBox() {
        var f = $("cmCodeForm"); if (!f) return;
        f.elements.code.closest(".field").hidden = false;
        $("cmSignInTitle").textContent = "Sign in to chat";
        document.querySelector("#cmSignIn .modal-head p").textContent = "We'll email you a 6-digit code. No password needed. Your email is never shown to others.";
    }

    /* ---------------- actions (event delegation) ---------------- */
    document.addEventListener("click", function (e) {
        var el = e.target.closest("[data-cm], .cm-card[data-slug]");
        if (!el) { if (e.target.classList && e.target.classList.contains("modal")) closeModal(e.target); return; }
        if (el.classList.contains("cm-card")) { e.preventDefault(); openGroup(el.getAttribute("data-slug"), true); return; }
        var a = el.getAttribute("data-cm");
        switch (a) {
            case "close": closeModal(el.closest(".modal")); break;
            case "create": openCreate(); break;
            case "change-location": askLocation(); break;
            case "locate": locate(); break;
            case "zip": zipSearch(); break;
            case "signin": requireSignIn(function () { }); break;
            case "signin-join": requireSignIn(function () { if (!(state.membership && state.membership.joined)) joinGroup(); }); break;
            case "signout": api("signout", {}, true).then(function () { state.me = null; renderMe(); if (state.slug) loadGroup(); toast("Signed out"); }); break;
            case "resend": resetSignInBox(); $("cmEmailForm").hidden = false; $("cmCodeForm").hidden = true; $("cmSignInMsg").textContent = ""; break;
            case "back": e.preventDefault(); closeGroup(true); break;
            case "join": joinGroup(); break;
            case "notify":
                if (!state.membership) return;
                var on = !state.membership.notify;
                el.disabled = true;
                api("setnotify", { g: state.slug, on: on ? "1" : "0" }, true).then(function (r) {
                    if (r.ok) { state.membership.notify = on; renderNotify(); toast(on ? "You'll get phone notifications from this group in the WildFireCheck app." : "Notifications off for this group."); }
                    else toast(r.message || "Couldn't change notifications.");
                }).catch(function () { toast("Couldn't change notifications."); }).then(function () { el.disabled = false; });
                break;
            case "leave":
                if (!confirm("Leave this group?")) return;
                api("leave", { g: state.slug }, true).then(function () { toast("You left the group."); loadGroup(); });
                break;
            case "share":
                var url = location.origin + groupUrl(state.slug);
                if (navigator.share) navigator.share({ title: state.group ? state.group.name : "WildFireCheck community", text: "Join our neighborhood wildfire chat", url: url }).catch(function () { });
                else if (navigator.clipboard) navigator.clipboard.writeText(url).then(function () { toast("Link copied. Share it with your neighbors!"); });
                else prompt("Copy this link:", url);
                break;
            case "members": showMembers(); break;
            case "photo": e.preventDefault(); openPhoto(el.getAttribute("href"), el.getAttribute("data-alt")); break;
            case "unattach": clearAttachment(); break;
            case "emoji": toggleEmoji(); break;
            case "mic": startVoice(); break;
            case "rec-cancel": stopVoice(false); break;
            case "rec-done": stopVoice(true); break;
            case "del":
                if (!confirm("Delete this message?")) return;
                api("deletemessage", { id: el.getAttribute("data-id") }, true).then(function (r) {
                    if (!r.ok) return toast(r.message, true);
                    removeMessages([el.getAttribute("data-id")]);
                });
                break;
            case "report":
                var reason = prompt("Why are you reporting this message? (optional)");
                if (reason === null) return;
                api("report", { id: el.getAttribute("data-id"), reason: reason }, true).then(function (r) { toast(r.message || "Reported.", !r.ok); });
                break;
            case "remove-user":
                if (!confirm("Remove " + el.getAttribute("data-name") + " from this group? They won't be able to post here again.")) return;
                api("removemember", { g: state.slug, user: el.getAttribute("data-user") }, true).then(function (r) {
                    toast(r.message || (r.ok ? "Removed." : "Couldn't remove."), !r.ok);
                    if (r.ok) { closeModal("cmMembersModal"); loadGroup(); }
                });
                break;
        }
    });
    document.addEventListener("keydown", function (e) {
        if (e.key === "Escape") { var m = document.querySelector(".modal.is-open"); if (m) closeModal(m); }
    });
    window.addEventListener("popstate", function () {
        var g = slugFromUrl();
        if (g) openGroup(g, false); else closeGroup(false);
    });
    document.addEventListener("visibilitychange", function () {
        if (document.hidden) stopPoll(); else if (state.slug) pollNow(false);
    });

    /* ---------------- boot ---------------- */
    function wireDrop() {
        var chat = document.querySelector(".cm-chat"); if (!chat) return;
        ["dragenter", "dragover"].forEach(function (ev) { chat.addEventListener(ev, function (e) {
            if (!document.querySelector("#cmPostForm")) return;
            if (e.dataTransfer && Array.prototype.indexOf.call(e.dataTransfer.types || [], "Files") > -1) { e.preventDefault(); chat.classList.add("is-drop"); }
        }); });
        ["dragleave", "drop"].forEach(function (ev) { chat.addEventListener(ev, function () { chat.classList.remove("is-drop"); }); });
        chat.addEventListener("drop", function (e) {
            if (!document.querySelector("#cmPostForm")) return;
            var f = e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files[0];
            if (f) { e.preventDefault(); attachPhoto(f); }
        });
    }

    function boot() {
        wireDrop();
        $("cmEmailForm").addEventListener("submit", submitEmail);
        $("cmCodeForm").addEventListener("submit", submitCode);
        $("cmCreateForm").addEventListener("submit", submitCreate);
        $("cmZip").addEventListener("keydown", function (e) { if (e.key === "Enter") { e.preventDefault(); zipSearch(); } });
        var radius = $("cmRadius");
        var paint = function () { radius.style.setProperty("--pct", ((radius.value - 0.5) / 9.5 * 100) + "%"); $("cmRadiusOut").textContent = radius.value + " mi"; };
        radius.addEventListener("input", function () { paint(); drawCreate(); });
        paint();

        state.loc = getLoc();
        $("cmPlace").textContent = placeText(state.loc);
        var link = signInFromLink(); // before reading the group from the address (the link can carry one)
        refreshMe().then(function () { if (link) confirmSignIn(link); });
        var g = slugFromUrl();
        if (g) openGroup(g, false);
        else loadGroups();
    }
    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", boot); else boot();
})();
