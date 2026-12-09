/* ==========================================================================
   WildFireCheck — homepage client app
   v2026-10-20b: performance + convenience pass
   - Loaded with `defer`. Tiny stubs in <head> cover early calls from ASP.NET
     startup scripts (closeCommentModal / wfcShowFires).
   - Fire check uses the ArcGIS REST API directly (fetch), so the answer appears
     before the heavy map library (~2 MB) has loaded.
   - The map library is lazy-loaded after the page has painted.
   - Remembers the last location/radius, supports shareable ?zip=92887 links,
     re-checks every 5 minutes while visible, pauses refreshes when hidden.
   Needs window.WFC = { hdnLat, hdnLon, refreshBtn, selectedFire, commentBox, timer }.
   ========================================================================== */
(function () {
    "use strict";

    var CFG = window.WFC || {};
    var HIGH_RISK_ZIPS = ["92708", "90210", "91737"];
    var NEW_FIRE_HOURS = 3;              // incidents discovered within this window count as "new"
    var LOOKBACK_DAYS = 7;
    var RECHECK_MS = 5 * 60 * 1000;
    var SAVED_TTL_MS = 60 * 24 * 3600 * 1000; // remembered location kept 60 days
    var INCIDENTS_URL = "https://services9.arcgis.com/RHVPKKiFTONKtxq3/arcgis/rest/services/USA_Wildfires_v1/FeatureServer/0";
    var PERIMETERS_URL = "https://services9.arcgis.com/RHVPKKiFTONKtxq3/arcgis/rest/services/USA_Wildfires_v1/FeatureServer/1";
    var ARCGIS_JS = "https://js.arcgis.com/4.29/";
    var ARCGIS_CSS = "https://js.arcgis.com/4.29/esri/themes/light/main.css";

    var state = {
        lat: null, lon: null, zip: null, label: null,
        radius: CFG.defaultRadius || 5,
        checkSeq: 0,
        lastCheck: 0,
        debounce: null
    };
    var map = { status: "idle", api: null, waiters: [] };

    var $ = function (id) { return document.getElementById(id); };
    function noop() { }

    /* ---------------- Storage (per-browser convenience only) ---------------- */
    function load(key) { try { return JSON.parse(localStorage.getItem("wfc." + key)); } catch (e) { return null; } }
    function save(key, v) { try { localStorage.setItem("wfc." + key, JSON.stringify(v)); } catch (e) { } }

    var ICONS = {
        check: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M20 6 9 17l-5-5"/></svg>',
        warn: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M10.3 3.9 1.8 18a2 2 0 0 0 1.7 3h17a2 2 0 0 0 1.7-3L13.7 3.9a2 2 0 0 0-3.4 0z"/><path d="M12 9v4M12 17h.01"/></svg>',
        fire: '<svg viewBox="0 0 24 24" fill="currentColor"><path d="M12 2c1 3.5 5 6 5 11a5 5 0 0 1-10 0c0-2.2 1-3.8 2-5 .3 1.6 1.2 2.6 2.3 3C10.6 8.6 11 5 12 2z"/></svg>',
        spin: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round"><path d="M21 12a9 9 0 1 1-6.2-8.6"/></svg>',
        pin: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 21s-7-6.2-7-12a7 7 0 0 1 14 0c0 5.8-7 12-7 12z"/><circle cx="12" cy="9" r="2.5"/></svg>'
    };

    function esc(s) {
        return String(s == null ? "" : s).replace(/[&<>"']/g, function (c) {
            return { "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c];
        });
    }
    function plural(n, one, many) { return n + " " + (n === 1 ? one : (many || one + "s")); }

    /* ---------------- Status card + risk bar ---------------- */
    function setStatus(level, title, detail) {
        var el = $("wildfireMessage");
        if (!el) return;
        var icon = { safe: ICONS.check, warn: ICONS.warn, danger: ICONS.fire, checking: ICONS.spin, idle: ICONS.pin }[level] || ICONS.pin;
        el.className = "status is-" + level;
        el.innerHTML = '<div class="status-icon" aria-hidden="true">' + icon + "</div><div><strong>" +
            esc(title) + "</strong>" + (detail || "") + "</div>";
    }

    function setRisk(level, text) {
        var bar = $("alert-ast-desktop-header");
        if (!bar) return;
        bar.className = "risk-bar is-" + level;
        var t = $("riskText");
        if (t) t.textContent = text; else bar.textContent = text;
    }

    function placeLabel() {
        if (state.label && state.zip) return state.label + " " + state.zip;
        if (state.zip) return "ZIP " + state.zip;
        return state.label || "your location";
    }

    /* ---------------- Fire check (REST, no map library needed) ---------------- */
    function dateNDaysAgo(n) {
        var d = new Date();
        d.setDate(d.getDate() - n);
        return d.getFullYear() + "-" + String(d.getMonth() + 1).padStart(2, "0") + "-" + String(d.getDate()).padStart(2, "0");
    }

    function arcQuery(url, params) {
        var base = {
            geometry: state.lon + "," + state.lat,
            geometryType: "esriGeometryPoint",
            inSR: "4326",
            spatialRel: "esriSpatialRelIntersects",
            distance: String(state.radius),
            units: "esriSRUnit_StatuteMile",
            returnGeometry: "false",
            f: "json"
        };
        for (var k in params) base[k] = params[k];
        var qs = Object.keys(base).map(function (k) { return encodeURIComponent(k) + "=" + encodeURIComponent(base[k]); }).join("&");
        return fetch(url + "/query?" + qs).then(function (r) {
            if (!r.ok) throw new Error("HTTP " + r.status);
            return r.json();
        }).then(function (j) {
            if (j.error) throw new Error(j.error.message || "query error");
            return j.features || [];
        });
    }

    function checkWildfires() {
        if (state.lat == null) return;
        var seq = ++state.checkSeq;
        state.lastCheck = Date.now();
        var r = state.radius;
        setStatus("checking", "Checking for fires…", "Looking within " + r + " mi of " + esc(placeLabel()) + ".");
        setRisk("checking", "Checking wildfire activity near " + placeLabel() + "…");

        var newCutoff = Date.now() - NEW_FIRE_HOURS * 3600 * 1000;
        Promise.all([
            arcQuery(INCIDENTS_URL, {
                where: "CAST(FireDiscoveryDateTime AS DATE) >= DATE '" + dateNDaysAgo(LOOKBACK_DAYS) + "'",
                outFields: "IncidentName,FireDiscoveryDateTime"
            }),
            arcQuery(PERIMETERS_URL, { where: "1=1", outFields: "IncidentName,GISAcres" })
        ]).then(function (res) {
            if (seq !== state.checkSeq) return; // a newer search replaced this one
            var fresh = [], recent = [], perimeterNames = [], perimeterAcres = 0;
            res[0].forEach(function (f) {
                var a = f.attributes || {};
                (a.FireDiscoveryDateTime >= newCutoff ? fresh : recent).push(a.IncidentName || "Unnamed fire");
            });
            res[1].forEach(function (f) {
                var a = f.attributes || {};
                if (a.IncidentName) perimeterNames.push(a.IncidentName);
                perimeterAcres += Number(a.GISAcres) || 0;
            });

            var where = esc(placeLabel());
            var names = fresh.concat(recent, perimeterNames).filter(function (v, i, arr) { return arr.indexOf(v) === i; });
            var nameLine = names.length ? "<br><span style='font-size:.85em'>" + esc(names.slice(0, 3).join(", ")) + (names.length > 3 ? " +" + (names.length - 3) + " more" : "") + "</span>" : "";
            var burnLine = perimeterAcres > 0.5 ? " Burn perimeters reaching this area total about " + Math.round(perimeterAcres).toLocaleString() + " acres." : "";
            var hi = state.zip && HIGH_RISK_ZIPS.indexOf(state.zip) > -1 ? " · High fire-risk area" : "";

            if (fresh.length) {
                setStatus("danger", plural(fresh.length, "new fire") + " within " + r + " mi",
                    "Reported in the last " + NEW_FIRE_HOURS + " hours near " + where + ". Check local emergency alerts and be ready to leave." + burnLine + nameLine);
                setRisk("danger", "New wildfire reported within " + r + " mi of " + placeLabel() + hi);
            } else if (recent.length || res[1].length) {
                setStatus("warn", (recent.length ? plural(recent.length, "fire") + " reported" : "Fire activity") + " within " + r + " mi",
                    "In the past " + LOOKBACK_DAYS + " days near " + where + "." + burnLine + nameLine);
                setRisk("warn", "Recent fire activity within " + r + " mi of " + placeLabel() + hi);
            } else {
                setStatus("safe", "No fires within " + r + " mi",
                    "Nothing reported near " + where + " in the past " + LOOKBACK_DAYS + " days." +
                    "<br><span style='font-size:.85em'>Checked " + new Date().toLocaleTimeString([], { hour: "numeric", minute: "2-digit" }) + " · re-checks every 5 min</span>");
                setRisk("safe", "No wildfires reported within " + r + " mi of " + placeLabel() + hi);
            }
        }).catch(function (err) {
            if (seq !== state.checkSeq) return;
            console.warn("Wildfire query failed", err);
            setStatus("warn", "Couldn't reach fire data", "The wildfire data service didn't respond. We'll retry automatically.");
            setRisk("idle", "Fire data temporarily unavailable");
        });
    }

    /* ---------------- Map (lazy-loaded) ---------------- */
    function whenMap(fn) {
        if (map.status === "ready") fn(map.api);
        else map.waiters.push(fn);
    }

    function loadMap() {
        if (map.status !== "idle") return;
        map.status = "loading";
        var css = document.createElement("link");
        css.rel = "stylesheet"; css.href = ARCGIS_CSS;
        document.head.appendChild(css);
        var s = document.createElement("script");
        s.src = ARCGIS_JS; s.async = true;
        s.onload = buildMap;
        s.onerror = function () {
            map.status = "failed";
            var mc = $("mapCard"); if (mc) mc.classList.add("map-failed");
        };
        document.head.appendChild(s);
    }

    function buildMap() {
        if (typeof require !== "function") { map.status = "failed"; return; }
        require([
            "esri/WebMap",
            "esri/views/MapView",
            "esri/Graphic",
            "esri/layers/GraphicsLayer",
            "esri/geometry/Circle"
        ], function (WebMap, MapView, Graphic, GraphicsLayer, Circle) {
            var webmap = new WebMap({
                portalItem: { id: "0edf4538d8ac4fa29c09f267183b3211" },
                basemap: "topo-vector"
            });
            var overlay = new GraphicsLayer({ title: "Search area" });
            var focusLayer = new GraphicsLayer({ title: "Selected fire" });
            webmap.addMany([overlay, focusLayer]);

            var view = new MapView({
                container: "viewDiv",
                map: webmap,
                center: state.lon != null ? [state.lon, state.lat] : [-119.4, 36.8],
                zoom: state.lon != null ? 9 : 5,
                constraints: { snapToZoom: false },
                popup: { dockEnabled: false }
            });
            view.ui.move("zoom", "top-right");

            map.api = {
                show: function (lat, lon, radius, zoom) {
                    overlay.removeAll();
                    var circle = new Circle({ center: [lon, lat], radius: radius, radiusUnit: "miles", geodesic: true });
                    overlay.add(new Graphic({
                        geometry: circle,
                        symbol: { type: "simple-fill", color: [238, 90, 43, 0.12], outline: { color: [238, 90, 43, 0.95], width: 2 } }
                    }));
                    overlay.add(new Graphic({
                        geometry: { type: "point", latitude: lat, longitude: lon },
                        symbol: { type: "simple-marker", color: [47, 95, 208, 1], size: "14px", outline: { color: [255, 255, 255, 1], width: 3 } }
                    }));
                    if (zoom !== false) view.goTo({ target: circle.extent.expand(1.15) }, { duration: 700 }).catch(noop);
                },
                focus: function (lat, lng) {
                    focusLayer.removeAll();
                    focusLayer.add(new Graphic({
                        geometry: { type: "point", latitude: lat, longitude: lng },
                        symbol: { type: "simple-marker", style: "circle", color: [198, 40, 40, 0.18], size: "34px", outline: { color: [198, 40, 40, 1], width: 2 } }
                    }));
                    view.goTo({ center: [lng, lat], zoom: 11 }, { duration: 900, easing: "ease-in-out" }).catch(noop);
                }
            };
            map.status = "ready";
            var mc = $("mapCard"); if (mc) mc.classList.add("map-ready");
            var w = map.waiters; map.waiters = [];
            w.forEach(function (fn) { fn(map.api); });
            if (state.lat != null) map.api.show(state.lat, state.lon, state.radius);
        }, function () { map.status = "failed"; });
    }

    function drawOnMap(zoom) {
        if (state.lat == null) return;
        if (map.status === "ready") map.api.show(state.lat, state.lon, state.radius, zoom);
        else loadMap(); // buildMap() draws the current location once ready
    }

    window.focusFireOnMap = function (lat, lng) {
        lat = parseFloat(lat); lng = parseFloat(lng);
        if (!isFinite(lat) || !isFinite(lng)) return;
        loadMap();
        whenMap(function (api) { api.focus(lat, lng); });
    };

    /* ---------------- Location ---------------- */
    function hiddenLatLon() {
        var a = $(CFG.hdnLat), b = $(CFG.hdnLon);
        var lat = a ? parseFloat(a.value) : NaN, lon = b ? parseFloat(b.value) : NaN;
        return (isFinite(lat) && isFinite(lon) && (lat !== 0 || lon !== 0)) ? { lat: lat, lon: lon } : null;
    }

    // Push coordinates to the server and refresh the nearest-fires list (async postback).
    function refreshServerList(lat, lon) {
        var a = $(CFG.hdnLat), b = $(CFG.hdnLon), btn = $(CFG.refreshBtn), rr = $(CFG.hdnRadius);
        if (!a || !b || !btn) return;
        a.value = lat; b.value = lon;
        if (rr) rr.value = state.radius; // the list uses the same radius as the slider
        showListLoading();
        btn.click();
    }

    // Single entry point whenever the location changes.
    function setLocation(lat, lon, opts) {
        opts = opts || {};
        state.lat = lat; state.lon = lon;
        state.zip = opts.zip || null;
        state.label = opts.label || null;
        save("loc", { lat: lat, lon: lon, zip: state.zip, label: state.label, ts: Date.now() });
        if (opts.updateUrl !== false) setUrlZip(state.zip);
        checkWildfires();
        drawOnMap();
        if (opts.refreshList !== false) refreshServerList(lat, lon);
        if (opts.lookupPlace) reverseGeocode(lat, lon);
        if (window.wfcTrack) setTimeout(function () { window.wfcTrack("ping"); }, 1500);
        clearTimeout(state.cmTimer);
        state.cmTimer = setTimeout(loadNearbyGroups, 800);
        var zi = $("zipInput"); if (zi && state.zip && !zi.value) zi.placeholder = state.zip;
    }

    function setUrlZip(zip) {
        if (!window.history.replaceState) return;
        try {
            var u = new URL(window.location.href);
            if (zip) u.searchParams.set("zip", zip); else u.searchParams.delete("zip");
            u.searchParams.delete("action");
            window.history.replaceState(null, "", u.pathname + (u.search ? u.search : "") + u.hash);
        } catch (e) { }
    }

    function reverseGeocode(lat, lon) {
        fetch("https://nominatim.openstreetmap.org/reverse?lat=" + lat + "&lon=" + lon + "&format=json&zoom=14&addressdetails=1")
            .then(function (r) { return r.json(); })
            .then(function (d) {
                var a = (d && d.address) || {};
                var z = a.postcode ? String(a.postcode).slice(0, 5) : null;
                var city = a.city || a.town || a.village || a.suburb || a.county || null;
                var st = a["ISO3166-2-lvl4"] ? a["ISO3166-2-lvl4"].split("-")[1] : null;
                if (state.lat !== lat) return; // location changed meanwhile
                state.zip = z || state.zip;
                state.label = city ? city + (st ? ", " + st : "") : state.label;
                save("loc", { lat: lat, lon: lon, zip: state.zip, label: state.label, ts: Date.now() });
                var zi = $("zipInput"); if (zi && state.zip && !zi.value) zi.placeholder = state.zip;
                checkWildfires(); // refresh wording with the place name
            }).catch(noop);
    }

    function geocodeZip(zip) {
        var cache = load("zipcache") || {};
        if (cache[zip]) return Promise.resolve(cache[zip]);
        return fetch("https://nominatim.openstreetmap.org/search?postalcode=" + encodeURIComponent(zip) + "&country=USA&format=json&limit=1&addressdetails=1")
            .then(function (r) { return r.json(); })
            .then(function (list) {
                if (!list || !list.length) return null;
                var a = list[0].address || {};
                var city = a.city || a.town || a.village || a.suburb || a.county || null;
                var st = a["ISO3166-2-lvl4"] ? a["ISO3166-2-lvl4"].split("-")[1] : null;
                var hit = { lat: parseFloat(list[0].lat), lon: parseFloat(list[0].lon), label: city ? city + (st ? ", " + st : "") : null };
                var keys = Object.keys(cache); if (keys.length > 30) delete cache[keys[0]];
                cache[zip] = hit; save("zipcache", cache);
                return hit;
            });
    }

    function startLocation() {
        // 1) Shareable link: /?zip=92887
        var urlZip = null;
        try { urlZip = new URL(window.location.href).searchParams.get("zip"); } catch (e) { }
        if (urlZip && /^\d{5}$/.test(urlZip)) {
            var zi = $("zipInput"); if (zi) zi.value = urlZip;
            return useZip();
        }
        // 2) Postback / server session already knows the location
        var hidden = hiddenLatLon();
        var saved = load("loc");
        if (hidden) {
            var same = saved && Math.abs(saved.lat - hidden.lat) < 1e-4 && Math.abs(saved.lon - hidden.lon) < 1e-4;
            return setLocation(hidden.lat, hidden.lon, { zip: same ? saved.zip : null, label: same ? saved.label : null, refreshList: false, updateUrl: false, lookupPlace: !same });
        }
        // 3) Returning visitor: use the remembered location, no permission prompt
        if (saved && saved.lat != null && Date.now() - (saved.ts || 0) < SAVED_TTL_MS) {
            setLocation(saved.lat, saved.lon, { zip: saved.zip, label: saved.label, updateUrl: false });
            return;
        }
        // 4) First visit: ask for location (fall back to ZIP search)
        if (!navigator.geolocation) {
            setStatus("idle", "Search by ZIP code", "Location isn't available in this browser.");
            setRisk("idle", "Enter a ZIP code to check wildfire activity");
            return;
        }
        navigator.geolocation.getCurrentPosition(function (pos) {
            setLocation(pos.coords.latitude, pos.coords.longitude, { lookupPlace: true, updateUrl: false });
        }, function () {
            setStatus("idle", "Search by ZIP code", "Location access is off. Enter a ZIP code above to check for nearby fires.");
            setRisk("idle", "Enter a ZIP code to check wildfire activity near you");
        }, { enableHighAccuracy: false, timeout: 12000, maximumAge: 600000 });
    }

    function useCurrentLocation() {
        if (!navigator.geolocation) return setStatus("idle", "Location unavailable", "Your browser doesn't support location. Search by ZIP instead.");
        var btn = $("btnLocate"); if (btn) btn.classList.add("is-loading");
        setStatus("checking", "Finding your location…", "");
        navigator.geolocation.getCurrentPosition(function (pos) {
            if (btn) btn.classList.remove("is-loading");
            var zi = $("zipInput"); if (zi) zi.value = "";
            setLocation(pos.coords.latitude, pos.coords.longitude, { lookupPlace: true });
            scrollToMapOnMobile();
        }, function () {
            if (btn) btn.classList.remove("is-loading");
            setStatus("idle", "Couldn't get your location", "Check your browser's location permission, or search by ZIP code.");
        }, { timeout: 12000 });
    }

    /* ---------------- Subscribe form: ZIP + radius, optional "Use my current location" ---------------- */
    // The exact point goes in two hidden fields (the server uses it instead of the ZIP's centre) and the ZIP is filled in.
    // Event delegation: the form is inside an UpdatePanel and is re-created after each postback.
    function subMsg(text, isErr) {
        var m = $("subLocMsg"); if (!m) return;
        m.hidden = !text; m.textContent = text || "";
        m.classList.toggle("is-err", !!isErr);
    }
    function subLocate(btn) {
        if (!navigator.geolocation) return subMsg("Your browser can't share location. Enter your ZIP code instead.", true);
        btn.disabled = true; btn.classList.add("is-loading");
        subMsg("Finding your location…");
        navigator.geolocation.getCurrentPosition(function (pos) {
            var lat = pos.coords.latitude, lon = pos.coords.longitude;
            fetch("https://nominatim.openstreetmap.org/reverse?lat=" + lat + "&lon=" + lon + "&format=json&zoom=18&addressdetails=1")
                .then(function (r) { return r.json(); })
                .then(function (d) {
                    var a = (d && d.address) || {};
                    var z = a.postcode ? (String(a.postcode).match(/\d{5}/) || [])[0] : null;
                    if (!z) throw new Error("no zip");
                    var city = a.city || a.town || a.village || a.suburb || a.county || "";
                    var zi = $(CFG.subZip), la = $(CFG.subLat), lo = $(CFG.subLon);
                    if (zi) { zi.value = z; zi.setAttribute("data-gps-zip", z); }
                    if (la) la.value = lat.toFixed(6);
                    if (lo) lo.value = lon.toFixed(6);
                    subMsg("Using your current location" + (city ? " in " + city : "") + " (ZIP " + z + "). Alerts are measured from this spot.");
                })
                .catch(function () { subMsg("We found your location but not its ZIP code. Please type your ZIP code.", true); })
                .then(function () { btn.disabled = false; btn.classList.remove("is-loading"); });
        }, function () {
            btn.disabled = false; btn.classList.remove("is-loading");
            subMsg("Couldn't get your location. Check your browser's location permission, or type your ZIP code.", true);
        }, { timeout: 12000, enableHighAccuracy: true });
    }
    document.addEventListener("click", function (e) {
        var b = e.target.closest && e.target.closest("#btnSubLocate");
        if (b) { e.preventDefault(); subLocate(b); }
    });
    document.addEventListener("input", function (e) {
        if (!CFG.subZip || e.target.id !== CFG.subZip) return;
        var zi = e.target;
        zi.value = zi.value.replace(/\D/g, "").slice(0, 5);
        // Typed a different ZIP: forget the current location (use that ZIP's centre instead)
        if (zi.getAttribute("data-gps-zip") && zi.value !== zi.getAttribute("data-gps-zip")) {
            var la = $(CFG.subLat), lo = $(CFG.subLon);
            if (la) la.value = ""; if (lo) lo.value = "";
            zi.removeAttribute("data-gps-zip");
            subMsg("");
        }
    });

    function useZip() {
        var input = $("zipInput");
        var zip = (input.value || "").trim();
        if (!/^\d{5}$/.test(zip)) {
            setStatus("idle", "Enter a 5-digit ZIP code", "For example: 92887.");
            input.focus();
            return;
        }
        var btn = $("btnZip"); if (btn) btn.classList.add("is-loading");
        setStatus("checking", "Looking up " + zip + "…", "");
        geocodeZip(zip).then(function (hit) {
            if (btn) btn.classList.remove("is-loading");
            if (!hit) {
                setStatus("idle", "ZIP code not found", "Double-check " + esc(zip) + " and try again.");
                return;
            }
            setLocation(hit.lat, hit.lon, { zip: zip, label: hit.label });
            scrollToMapOnMobile();
        }).catch(function () {
            if (btn) btn.classList.remove("is-loading");
            setStatus("warn", "Lookup failed", "We couldn't look up that ZIP code. Please try again.");
        });
    }

    function scrollToMapOnMobile() {
        if (window.matchMedia("(max-width: 1024px)").matches) {
            var m = $("mapCard"); if (m) m.scrollIntoView({ behavior: "smooth", block: "start" });
        }
    }

    /* ---------------- Community: nearby neighborhood chats ---------------- */
    function loadNearbyGroups() {
        var list = $("cmHomeList"); if (!list || state.lat == null) return;
        fetch("/CommunityApi.ashx?action=groups&lat=" + state.lat + "&lon=" + state.lon, { credentials: "same-origin" })
            .then(function (r) { return r.json(); })
            .then(function (r) {
                if (!r || !r.ok) return;
                var gs = (r.groups || []).slice(0, 3);
                var where = esc(placeLabel());
                if (!gs.length) {
                    $("cmHomeSub").innerHTML = "No neighborhood group near " + where + " yet. Start one and invite your neighbors.";
                    $("cmHomeBtn").textContent = "Start a group";
                    list.innerHTML = "";
                    return;
                }
                $("cmHomeSub").innerHTML = "Groups near " + where + ". Share updates and check on each other.";
                $("cmHomeBtn").textContent = "See all groups";
                list.innerHTML = gs.map(function (g) {
                    var tag = g.joined ? '<span class="cm-tag joined">Joined</span>' : (g.inside ? '<span class="cm-tag in">Your area</span>' : '<span class="cm-tag out">' + g.distance + " mi away</span>");
                    return '<a class="cm-card" href="/community/' + encodeURIComponent(g.slug) + '"><h3>' + esc(g.name) + "</h3>" + tag +
                        '<div class="cm-sub"><span>' + esc(g.place || "Neighborhood") + "</span><span>" + g.members + " member" + (g.members === 1 ? "" : "s") + "</span></div></a>";
                }).join("");
            }).catch(noop);
    }

    /* ---------------- Fire list (server-rendered GridView) ---------------- */
    function showListLoading() {
        var ph = $("fireListPlaceholder");
        if (!ph) return;
        if (document.querySelector("#fireList .fire-card")) return; // keep current list visible while refreshing
        ph.className = "";
        ph.innerHTML = '<div class="skeleton"></div><div class="skeleton"></div><div class="skeleton"></div>';
        ph.hidden = false;
    }

    function hydrateList() {
        var cards = document.querySelectorAll("#fireList .fire-card");
        var grid = document.querySelector("#fireList .fire-grid") || document.querySelector("#fireList .empty-state:not(#fireListPlaceholder)");
        var ph = $("fireListPlaceholder");
        if (ph && grid) ph.hidden = true;
        var pill = $("fireCount");
        if (pill) {
            pill.hidden = cards.length === 0;
            pill.textContent = cards.length;
        }
        var sub = $("fireListSub");
        if (sub) sub.textContent = "Last 7 days · within " + state.radius + " mi";
        sortList();
    }

    /* ---------------- Fire list order: Newest (default) or Closest ---------------- */
    var listSort = load("listSort") === "near" ? "near" : "new";
    function sortList() {
        document.querySelectorAll(".fires-sort [data-sort]").forEach(function (b) {
            b.setAttribute("aria-pressed", b.getAttribute("data-sort") === listSort ? "true" : "false");
        });
        var cards = Array.prototype.slice.call(document.querySelectorAll("#fireList .fire-card"));
        if (cards.length < 2) return;
        // Each card sits in its own table row (GridView); move whole rows
        var rows = cards.map(function (c) { return c.closest("tr") || c; });
        var parent = rows[0].parentNode;
        if (!parent) return;
        var num = function (el, attr) { var v = parseFloat(el.querySelector(".fire-card").getAttribute(attr)); return isFinite(v) ? v : null; };
        rows.sort(function (x, y) {
            var tx = num(x, "data-time"), ty = num(y, "data-time"), dx = num(x, "data-dist"), dy = num(y, "data-dist");
            if (listSort === "near") return (dx == null ? 1e9 : dx) - (dy == null ? 1e9 : dy) || (ty || 0) - (tx || 0);
            return (ty || 0) - (tx || 0) || (dx == null ? 1e9 : dx) - (dy == null ? 1e9 : dy);
        });
        rows.forEach(function (r) { parent.appendChild(r); });
    }

    /* ---------------- Modals ---------------- */
    var lastFocus = null;
    function openModal(id) {
        var m = $(id); if (!m) return;
        lastFocus = document.activeElement;
        m.classList.add("is-open");
        document.body.classList.add("modal-open");
        m.querySelectorAll("img[data-src]").forEach(function (img) { img.src = img.getAttribute("data-src"); img.removeAttribute("data-src"); });
        var f = m.querySelector("textarea, .modal-close");
        if (f) setTimeout(function () { f.focus(); }, 30);
    }
    function closeModal(m) {
        if (typeof m === "string") m = $(m);
        if (!m) return;
        m.classList.remove("is-open");
        if (!document.querySelector(".modal.is-open")) document.body.classList.remove("modal-open");
        if (lastFocus && lastFocus.focus) lastFocus.focus();
    }

    function openCommentModal(fireName, hiddenDivId) {
        $("modalTitle").textContent = fireName;
        var hf = $(CFG.selectedFire); if (hf) hf.value = fireName;
        var src = $(hiddenDivId);
        $("modalCommentsBody").innerHTML = src ? src.innerHTML : "";
        openModal("commentModal");
    }
    function closeCommentModal() { closeModal("commentModal"); }

    /* ---------------- Misc UI ---------------- */
    // Button busy state for server buttons; returns false to cancel if validation fails.
    function busy(btn, group, label) {
        if (group && typeof Page_ClientValidate === "function" && !Page_ClientValidate(group)) return false;
        btn.classList.add("is-loading");
        if (label) { if (btn.tagName === "INPUT") btn.value = label; else btn.textContent = label; }
        return true;
    }

    function paintSlider(s) {
        var pct = ((s.value - s.min) / (s.max - s.min)) * 100;
        s.style.setProperty("--pct", pct + "%");
    }

    // Pause the ASP.NET Timer (server list refresh) while the tab is hidden; catch up when visible.
    function setServerTimer(enabled) {
        if (!CFG.timer || typeof $find !== "function") return;
        try { var t = $find(CFG.timer); if (t && t.set_enabled) t.set_enabled(enabled); } catch (e) { }
    }

    function wireUi() {
        // Nav toggle
        var nav = $("siteNav"), tog = $("navToggle");
        if (tog) tog.addEventListener("click", function () {
            var open = nav.classList.toggle("is-open");
            tog.setAttribute("aria-expanded", open ? "true" : "false");
        });
        document.querySelectorAll(".nav-links a").forEach(function (a) {
            a.addEventListener("click", function () { nav.classList.remove("is-open"); });
        });

        // Radius slider (remembered per browser)
        var slider = $("radiusSlider");
        var savedRadius = parseInt(load("radius"), 10);
        if (savedRadius >= 1 && savedRadius <= 100) state.radius = savedRadius;
        if (slider) {
            slider.value = state.radius;
            $("radiusValue").textContent = state.radius;
            paintSlider(slider);
            slider.addEventListener("input", function () {
                state.radius = parseInt(slider.value, 10);
                $("radiusValue").textContent = state.radius;
                paintSlider(slider);
                save("radius", state.radius);
                clearTimeout(state.debounce);
                state.debounce = setTimeout(function () {
                    checkWildfires(); drawOnMap();
                    if (state.lat != null) refreshServerList(state.lat, state.lon); // list follows the radius too
                }, 500);
            });
        }

        // Search controls
        var zb = $("btnZip"); if (zb) zb.addEventListener("click", useZip);
        var lb = $("btnLocate"); if (lb) lb.addEventListener("click", useCurrentLocation);
        var zi = $("zipInput");
        if (zi) zi.addEventListener("keydown", function (e) {
            if (e.key === "Enter") { e.preventDefault(); useZip(); } // don't submit the ASP.NET form
        });
        if (zi) zi.addEventListener("input", function () { zi.value = zi.value.replace(/\D/g, "").slice(0, 5); });

        // Newest / Closest buttons
        document.querySelectorAll(".fires-sort [data-sort]").forEach(function (b) {
            b.addEventListener("click", function () {
                listSort = b.getAttribute("data-sort");
                save("listSort", listSort);
                sortList();
                var box = $("panelResults"); if (box) box.scrollTop = 0;
            });
        });

        // Fire list: event delegation survives UpdatePanel refreshes
        var list = $("fireList");
        if (list) {
            list.addEventListener("click", function (e) {
                var card = e.target.closest(".fire-card"); if (!card) return;
                e.preventDefault();
                if (e.target.closest(".js-comments")) {
                    openCommentModal(card.getAttribute("data-fire"), card.getAttribute("data-comments"));
                    return;
                }
                scrollToMapOnMobile();
                window.focusFireOnMap(card.getAttribute("data-lat"), card.getAttribute("data-lng"));
            });
            list.addEventListener("keydown", function (e) {
                if (e.key === "Enter" && e.target.classList && e.target.classList.contains("fire-card")) e.target.click();
            });
        }

        // Results area: visible scrollbar + "More fires" hint when there is more to see
        var box = $("panelResults"), more = $("resultsMore");
        if (box && more) {
            var upd = function () {
                var scrollable = box.scrollHeight - box.clientHeight > 8;
                var atEnd = box.scrollTop + box.clientHeight >= box.scrollHeight - 24;
                more.hidden = !scrollable || atEnd;
                box.classList.toggle("is-scrolled", box.scrollTop > 4);
            };
            var raf = 0, queue = function () { if (!raf) raf = requestAnimationFrame(function () { raf = 0; upd(); }); };
            box.addEventListener("scroll", queue, { passive: true });
            window.addEventListener("resize", queue);
            if (window.MutationObserver) new MutationObserver(queue).observe(box, { childList: true, subtree: true, characterData: true });
            more.addEventListener("click", function () {
                box.scrollBy({ top: Math.max(160, box.clientHeight * 0.8), behavior: "smooth" });
            });
            upd();
        }

        // Generic modal open/close
        document.addEventListener("click", function (e) {
            var o = e.target.closest("[data-open-modal]");
            if (o) { e.preventDefault(); openModal(o.getAttribute("data-open-modal")); return; }
            var c = e.target.closest("[data-close-modal]");
            if (c) { closeModal(c.closest(".modal")); return; }
            if (e.target.classList && e.target.classList.contains("modal")) closeModal(e.target);
        });
        document.addEventListener("keydown", function (e) {
            if (e.key === "Escape") { var m = document.querySelector(".modal.is-open"); if (m) closeModal(m); }
        });

        // Back to top
        var top = $("myBtn");
        if (top) {
            window.addEventListener("scroll", function () { top.classList.toggle("show", window.scrollY > 600); }, { passive: true });
            top.addEventListener("click", function () { window.scrollTo({ top: 0, behavior: "smooth" }); });
        }

        // Re-hydrate after every UpdatePanel async postback (5-min timer, location refresh)
        if (window.Sys && Sys.WebForms && Sys.WebForms.PageRequestManager) {
            Sys.WebForms.PageRequestManager.getInstance().add_endRequest(hydrateList);
        }
        hydrateList();

        // Auto re-check while the tab is visible; pause everything when hidden
        setInterval(function () {
            if (!document.hidden && state.lat != null && Date.now() - state.lastCheck >= RECHECK_MS - 1000) checkWildfires();
        }, 60 * 1000);
        document.addEventListener("visibilitychange", function () {
            setServerTimer(!document.hidden);
            if (!document.hidden && state.lat != null && Date.now() - state.lastCheck >= RECHECK_MS) {
                checkWildfires();
                refreshServerList(state.lat, state.lon);
            }
        });

        startLocation();

        // Load the map library once the page has painted (keeps first load fast)
        var kick = function () { ("requestIdleCallback" in window) ? requestIdleCallback(loadMap, { timeout: 2500 }) : setTimeout(loadMap, 300); };
        if (document.readyState === "complete") kick(); else window.addEventListener("load", kick);
        // ...or immediately if the user interacts with the map area first
        var mc = $("mapCard");
        if (mc) ["pointerenter", "touchstart", "focusin"].forEach(function (ev) { mc.addEventListener(ev, loadMap, { once: true, passive: true }); });
    }

    /* ---------------- Public API (also used by code-behind startup scripts) ---------------- */
    window.WFCApp = { initMap: loadMap, busy: busy, openModal: openModal, closeModal: closeModal };
    window.openCommentModal = openCommentModal;
    window.closeCommentModal = closeCommentModal;
    window.wfcShowFires = hydrateList;
    window.useZip = useZip;
    window.useCurrentLocation = useCurrentLocation;
    // Legacy no-ops kept so older startup scripts never throw
    window.openNav = hydrateList;
    window.closeNav = noop;
    window.topFunction = function () { window.scrollTo({ top: 0, behavior: "smooth" }); };

    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", wireUi);
    else wireUi();
})();
