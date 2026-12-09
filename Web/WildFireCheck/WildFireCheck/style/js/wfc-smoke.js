/* ==========================================================================
   WildFireCheck — animated smoke background for the homepage hero (#live)
   - Pure canvas, no images. Rendered at half resolution (CSS blurs/upscales).
   - ~30 fps cap; pauses when the hero is off-screen or the tab is hidden.
   - prefers-reduced-motion: draws a single still frame.
   ========================================================================== */
(function () {
    "use strict";
    var canvas = document.getElementById("smokeCanvas");
    if (!canvas || !canvas.getContext) return;
    var ctx = canvas.getContext("2d");
    var reduce = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    var SCALE = 0.5, FRAME_MS = 33;
    var W = 1, H = 1, puffs = [], embers = [], running = false, onScreen = true, last = 0, raf = 0;

    // Pre-rendered smoke sprites (grey and fire-lit)
    function sprite(inner, mid) {
        var s = document.createElement("canvas");
        s.width = s.height = 256;
        var g = s.getContext("2d");
        var rg = g.createRadialGradient(128, 128, 0, 128, 128, 128);
        rg.addColorStop(0, inner);
        rg.addColorStop(0.45, mid);
        rg.addColorStop(1, "rgba(0,0,0,0)");
        g.fillStyle = rg;
        g.fillRect(0, 0, 256, 256);
        return s;
    }
    var GREY = sprite("rgba(196,184,174,0.80)", "rgba(128,116,108,0.34)");
    var WARM = sprite("rgba(255,140,70,0.78)", "rgba(196,78,30,0.32)");

    function rand(a, b) { return a + Math.random() * (b - a); }

    function newPuff(anywhere) {
        var big = Math.max(W, H);
        return {
            x: rand(-0.1, 1.1) * W,
            y: anywhere ? rand(0, 1.1) * H : H + rand(0.05, 0.35) * big,
            r: rand(0.18, 0.42) * big,
            vx: rand(-0.12, 0.22),          // gentle drift to the right (wind)
            vy: -rand(0.12, 0.34),
            rot: rand(0, Math.PI * 2),
            vr: rand(-0.0025, 0.0025),
            a: rand(0.35, 0.75),
            warm: Math.random() < 0.42,
            grow: rand(1.0004, 1.0012)
        };
    }

    function newEmber() {
        return { x: rand(0.05, 0.95) * W, y: H + 4, vx: rand(-0.35, 0.45), vy: -rand(0.5, 1.4), life: 1, decay: rand(0.003, 0.008), s: rand(0.6, 1.8), flick: rand(0, 6) };
    }

    function resize() {
        var r = canvas.getBoundingClientRect();
        W = canvas.width = Math.max(1, Math.round(r.width * SCALE));
        H = canvas.height = Math.max(1, Math.round(r.height * SCALE));
        var count = Math.round(Math.min(34, Math.max(16, (W * H) / 9000)));
        puffs = [];
        for (var i = 0; i < count; i++) puffs.push(newPuff(true));
        embers = [];
        if (reduce) draw(0);
    }

    function background() {
        var bg = ctx.createLinearGradient(0, 0, 0, H);
        bg.addColorStop(0, "#0c0908");
        bg.addColorStop(0.55, "#1a0f0b");
        bg.addColorStop(1, "#3a160a");
        ctx.globalCompositeOperation = "source-over";
        ctx.globalAlpha = 1;
        ctx.fillStyle = bg;
        ctx.fillRect(0, 0, W, H);
    }

    function glow(t) {
        // flickering fire glow along the bottom edge
        var f = 0.85 + Math.sin(t / 380) * 0.06 + Math.sin(t / 137) * 0.04;
        var g = ctx.createRadialGradient(W * 0.5, H * 1.08, 0, W * 0.5, H * 1.08, Math.max(W, H) * 0.75 * f);
        g.addColorStop(0, "rgba(255,112,40,0.85)");
        g.addColorStop(0.35, "rgba(238,90,43,0.38)");
        g.addColorStop(1, "rgba(238,90,43,0)");
        ctx.globalCompositeOperation = "lighter";
        ctx.fillStyle = g;
        ctx.fillRect(0, 0, W, H);
        var g2 = ctx.createRadialGradient(W * 0.15, H * 1.05, 0, W * 0.15, H * 1.05, W * 0.45);
        g2.addColorStop(0, "rgba(255,80,20," + (0.45 * f) + ")");
        g2.addColorStop(1, "rgba(255,80,20,0)");
        ctx.fillStyle = g2;
        ctx.fillRect(0, 0, W, H);
    }

    function draw(t, dt) {
        dt = dt || 1;
        background();
        glow(t);

        // smoke
        ctx.globalCompositeOperation = "screen";
        for (var i = 0; i < puffs.length; i++) {
            var p = puffs[i];
            if (!reduce) {
                p.x += p.vx * dt; p.y += p.vy * dt; p.rot += p.vr * dt;
                p.r *= Math.pow(p.grow, dt);
            }
            var yn = p.y / H; // 1 = bottom, 0 = top
            var fade = Math.max(0, Math.min(1, (yn + 0.25) * 1.4)) * Math.max(0, Math.min(1, (1.35 - yn) * 2));
            if (p.y + p.r < -10 || p.x - p.r > W * 1.2) { puffs[i] = newPuff(false); continue; }
            ctx.globalAlpha = p.a * fade;
            ctx.save();
            ctx.translate(p.x, p.y);
            ctx.rotate(p.rot);
            ctx.drawImage(p.warm && yn > 0.45 ? WARM : GREY, -p.r, -p.r, p.r * 2, p.r * 2);
            ctx.restore();
        }

        // embers
        if (!reduce) {
            if (embers.length < 46 && Math.random() < 0.5 * dt) embers.push(newEmber());
            ctx.globalCompositeOperation = "lighter";
            for (var j = embers.length - 1; j >= 0; j--) {
                var e = embers[j];
                e.x += (e.vx + Math.sin((t / 400) + e.flick) * 0.25) * dt;
                e.y += e.vy * dt;
                e.life -= e.decay * dt;
                if (e.life <= 0 || e.y < -5) { embers.splice(j, 1); continue; }
                var fl = 0.6 + Math.sin(t / 70 + e.flick) * 0.4;
                ctx.globalAlpha = Math.max(0, e.life) * fl;
                ctx.fillStyle = e.life > 0.5 ? "#ffd27a" : "#ff7a2e";
                ctx.beginPath();
                ctx.arc(e.x, e.y, e.s, 0, Math.PI * 2);
                ctx.fill();
            }
        }
        ctx.globalAlpha = 1;
        ctx.globalCompositeOperation = "source-over";
    }

    function loop(t) {
        raf = 0;
        if (!running) return;
        if (t - last >= FRAME_MS) {
            var dt = last ? Math.min(3, (t - last) / 16.7) : 1;
            last = t;
            draw(t, dt);
        }
        raf = requestAnimationFrame(loop);
    }

    function setRunning() {
        var should = !reduce && onScreen && !document.hidden;
        if (should && !running) { running = true; last = 0; if (!raf) raf = requestAnimationFrame(loop); }
        else if (!should) running = false;
    }

    resize();
    draw(0);
    canvas.classList.add("is-ready");

    var rt;
    window.addEventListener("resize", function () { clearTimeout(rt); rt = setTimeout(resize, 150); }, { passive: true });
    document.addEventListener("visibilitychange", setRunning);
    if ("IntersectionObserver" in window) {
        new IntersectionObserver(function (entries) { onScreen = entries[0].isIntersecting; setRunning(); }, { threshold: 0 }).observe(canvas);
    }
    setRunning();
})();
