/* page.js — the core page script injected into every youtube.com page on
 * load (MainPage.xaml.cs joins it after the adblocker and evals both).
 *
 * Contents:
 *   1. navigator.* UA override (Samsung Tizen Smart TV) — client-side gate.
 *   2. Context-menu suppression (kiosk feel).
 *   3. Touch hardening: the TV page is a fixed, focus-driven canvas laid out
 *      for ~1280px, so the browser's own panning / pinch / double-tap zoom
 *      are switched off — they only fight the gesture layer (IE11 stops
 *      delivering touch events once it starts a pan). Text fields keep
 *      native behaviour.
 *   4. __pressKey: one leanback key press on the focused element. The app's
 *      D-pad (C# InjectKey) and the touch gestures both use it, so behaviour
 *      is identical everywhere. Same event shape as the C# fallback template
 *      (key + code + patched keyCode/which/charCode).
 *   5. __tvBoost (content size, substituted by C# for __BOOST__) + __fitTv:
 *      scales the TV shell to the WebView width, times the boost, clamped.
 *   6. __scanVideo: current-video detection for the live tile (poster/src
 *      -> 11-char id, else URL ?v=, else document title), debounced.
 *   7. __togglePlay: play/pause the on-screen video through the media
 *      element itself (used by the video tap and the app's PLAY button).
 *   8. Touch gestures. The leanback UI is remote-first: its own script only
 *      uses touch as an "is the user active" timer — navigation is entirely
 *      keyboard + DOM focus (tabindex). So touch is mapped onto that model:
 *        - swipe right / left  = the remote's ▶ / ◀  (focus moves that way)
 *        - swipe up / down     = the remote's ▲ / ▼
 *        - tap a card          = focus it, then Enter  (= the remote's OK)
 *        - tap the video       = play / pause
 *        - tap anything else   = the native click passes through
 *      Swipes mean exactly what the arrow buttons mean (the cursor follows
 *      the finger), one step per swipe, so nothing overshoots.
 *      Every threshold is a share of the layout viewport width: the page has
 *      no viewport meta and is zoom-fitted, so a fixed pixel value would be
 *      a hair-trigger at one size and a mile at another.
 *      A short suppress window after each synthesized tap command stops IE's
 *      compatibility click from activating the same card a second time.
 */
(function () { try {
    var u = "__UA__", p = "__PLATFORM__";
    Object.defineProperty(navigator, 'userAgent', { get: function () { return u; }, configurable: true });
    Object.defineProperty(navigator, 'platform', { get: function () { return p; }, configurable: true });
    Object.defineProperty(navigator, 'appVersion', { get: function () { return u.replace(/^Mozilla\//, ''); }, configurable: true });
    Object.defineProperty(navigator, 'vendor', { get: function () { return 'Samsung Electronics'; }, configurable: true });
    document.addEventListener('contextmenu', function (e) { e.preventDefault(); }, true);

    try {
        var ts = document.createElement('style');
        ts.textContent = 'html,body,body *{-ms-touch-action:none !important;-ms-user-select:none !important}' +
            'input,textarea,[contenteditable],[contenteditable] *{-ms-touch-action:auto !important;-ms-user-select:text !important}';
        (document.head || document.documentElement).appendChild(ts);
    } catch (e) {}

    window.__pressKey = function (name) {
        try {
            var M = { up: ['ArrowUp', 'ArrowUp', 38], down: ['ArrowDown', 'ArrowDown', 40],
                      left: ['ArrowLeft', 'ArrowLeft', 37], right: ['ArrowRight', 'ArrowRight', 39],
                      enter: ['Enter', 'Enter', 13], back: ['Escape', 'Escape', 27],
                      space: [' ', 'Space', 32], backspace: ['Backspace', 'Backspace', 8] };
            var m = M[name]; if (!m) return;
            var key = m[0], code = m[1], kc = m[2];
            function mk(t) {
                var ev = null;
                try { ev = new KeyboardEvent(t, { bubbles: true, cancelable: true, key: key, code: code, view: window }); } catch (e) {}
                if (!ev) { try { ev = document.createEvent('KeyboardEvent'); ev.initKeyboardEvent(t, true, true, window, key, 0, false, false, false, false); } catch (e) {} }
                if (!ev) return null;
                try { Object.defineProperty(ev, 'keyCode', { get: function () { return kc; } }); } catch (e) {}
                try { Object.defineProperty(ev, 'which', { get: function () { return kc; } }); } catch (e) {}
                try { Object.defineProperty(ev, 'charCode', { get: function () { return 0; } }); } catch (e) {}
                try { Object.defineProperty(ev, 'location', { get: function () { return 0; } }); } catch (e) {}
                return ev;
            }
            function send(t) {
                var ev = mk(t); if (!ev) return;
                var tgt = document.activeElement;
                if (!tgt || tgt === document) tgt = document.body || document.documentElement || document;
                try { tgt.dispatchEvent(ev); } catch (e) {}
            }
            send('keydown'); send('keyup');
        } catch (e) {}
    };

    window.__tvBoost = __BOOST__;
    window.__fitTv = function () {
        try {
            var r = document.documentElement, b = document.body || r;
            // The leanback TV shell is laid out for a ~1280px TV canvas.
            // Scale it to the WebView width (contain), multiply by __tvBoost
            // (content size setting; sides clip but focus scrolls into view),
            // then clamp.
            var cw = Math.max(r.scrollWidth || 0, b.scrollWidth || 0, r.offsetWidth || 0, 1280);
            var vw = window.innerWidth || r.clientWidth;
            var z = (vw / cw) * (window.__tvBoost || 1);
            if (z < 0.30) z = 0.30;
            if (z > 2.0) z = 2.0;
            b.style.zoom = z; r.style.zoom = z;
            b.style.overflowX = 'hidden'; r.style.overflowX = 'hidden';
        } catch (e) {}
    };
    window.__fitTv();
    setTimeout(function () { try { window.__fitTv(); } catch (e) {} }, 600);
    setTimeout(function () { try { window.__fitTv(); } catch (e) {} }, 2200);
    try {
        var _t = null;
        var _o = new MutationObserver(function () {
            if (_t) return;
            _t = setTimeout(function () { _t = null; try { window.__fitTv(); } catch (e) {} }, 300);
        });
        _o.observe(document.documentElement || document.body, { childList: true, subtree: true });
    } catch (e) {}
    window.addEventListener('resize', function () { try { window.__fitTv(); } catch (e) {} });

    // ---- Live-tile video detection -------------------------------------
    // The MutationObserver is debounced (300ms) — the leanback DOM mutates
    // constantly and an un-debounced scan was burning CPU.
    window.__lastVid = '';
    window.__scanVideo = function () {
        try {
            var id = null, title = null;
            var v = document.querySelector('video');
            if (v) {
                var p = v.getAttribute('poster') || '';
                var m = p.match(/\/vi\/([A-Za-z0-9_-]{11})\//);
                if (!m) { var s = v.currentSrc || v.src || ''; m = s.match(/\/vi\/([A-Za-z0-9_-]{11})\//); }
                if (m) id = m[1];
            }
            if (!id) { var m2 = (location.href || '').match(/[?&#]v=([A-Za-z0-9_-]{11})/); if (m2) id = m2[1]; }
            var tt = (document.title || '').replace(/\s*[-\u2013]\s*YouTube\s*$/i, '').trim();
            if (tt && tt.toLowerCase() !== 'youtube' && tt.length < 200) title = tt;
            var key = id || ('t:' + (title || ''));
            if (!key || key === 't:') return;
            if (key === window.__lastVid) return;
            window.__lastVid = key;
            try { window.external.notify(JSON.stringify({ type: 'video', id: id, title: title })); } catch (e) {}
        } catch (e) {}
    };
    setInterval(window.__scanVideo, 3000);
    try {
        var _vt = null;
        var _vm = new MutationObserver(function () {
            if (_vt) return;
            _vt = setTimeout(function () { _vt = null; try { window.__scanVideo(); } catch (e) {} }, 300);
        });
        _vm.observe(document.documentElement, { childList: true, subtree: true, attributes: true, attributeFilter: ['poster', 'src', 'title'] });
    } catch (e) {}
    window.__scanVideo();

    // ---- Play / pause ------------------------------------------------------
    // Done through the media element so it works whatever keys the player
    // happens to bind; the player follows the element's own play/pause events.
    window.__togglePlay = function () {
        try {
            var v = document.querySelector('video');
            if (!v) return false;
            if (v.paused) v.play(); else v.pause();
            return true;
        } catch (e) { return false; }
    };

    // ---- Touch gestures ----------------------------------------------------
    window.__suppressClickUntil = 0;
    document.addEventListener('click', function (e) {
        try { if (Date.now() < window.__suppressClickUntil) { e.preventDefault(); e.stopPropagation(); } } catch (x) {}
    }, true);
    try { (function () {
        var sx = 0, sy = 0, st = 0, tracking = false;

        function width() {
            try { return Math.max(320, window.innerWidth || document.documentElement.clientWidth || 480); }
            catch (e) { return 480; }
        }
        function isText(t) {
            for (var n = t; n && n !== document.body; n = n.parentNode) {
                var tn = (n.tagName || '').toLowerCase();
                if (tn === 'input' || tn === 'textarea' || n.isContentEditable) return true;
            }
            return false;
        }
        // What did the finger land on? Walk up from the target: a control with
        // a tabindex is a focusable card (unless it sits inside the player,
        // where the player root ends the search so overlay controls still
        // count); the player root itself means "the video area".
        function classify(t) {
            for (var n = t; n && n !== document.body && n !== document; n = n.parentNode) {
                var c = n.className;
                if (typeof c === 'string' && c.indexOf('html5-video-player') > -1) return { focus: null, player: true };
                if (n.getAttribute) {
                    var ti = n.getAttribute('tabindex');
                    if (ti !== null && ti !== '') return { focus: n, player: false };
                }
            }
            return { focus: null, player: false };
        }
        function cancel(e) { try { e.preventDefault(); } catch (x) {} }

        document.addEventListener('touchstart', function (e) {
            try {
                tracking = false;
                // A second finger abandons the gesture rather than guessing
                // which one the user means.
                if (e.touches.length !== 1) return;
                var t = e.touches[0];
                sx = t.clientX; sy = t.clientY; st = Date.now(); tracking = true;
            } catch (x) {}
        }, false);
        document.addEventListener('touchcancel', function () { tracking = false; }, false);
        document.addEventListener('touchend', function (e) {
            try {
                if (!tracking) return;
                tracking = false;
                if (e.changedTouches.length !== 1 || isText(e.target)) return;
                // Right after a tap command: swallow this touch and its click
                // (also debounces accidental double taps).
                if (Date.now() < window.__suppressClickUntil) { cancel(e); return; }

                var t = e.changedTouches[0];
                var dx = t.clientX - sx, dy = t.clientY - sy, dt = Date.now() - st;
                var w = width();
                var tap = Math.max(10, w * 0.03);      // "the finger didn't really move"
                var th = Math.max(36, w * 0.045);     // "that was a swipe"
                var ax = Math.abs(dx), ay = Math.abs(dy);

                if ((ax > th || ay > th) && (ax >= ay * 1.15 || ay >= ax * 1.15)) {
                    // Swipe = the arrow key in the same direction. No lockout
                    // afterwards: "swipe, then tap" done quickly must work,
                    // and a swipe this long never produces a click anyway.
                    cancel(e);
                    if (ax >= ay * 1.15) window.__pressKey(dx > 0 ? 'right' : 'left');
                    else window.__pressKey(dy < 0 ? 'up' : 'down');
                    return;
                }
                // Between "tap" and "swipe", or a long hold: leave it alone.
                if (ax >= tap || ay >= tap || dt >= 500) return;

                var hit = classify(e.target);
                if (hit.player) {
                    window.__suppressClickUntil = Date.now() + 400;
                    cancel(e);
                    window.__togglePlay();
                } else if (hit.focus) {
                    // Focus the tapped card, then Enter on the next tick: the app
                    // settles focus asynchronously, and Enter then opens exactly
                    // the tapped card, just like the remote's OK button.
                    window.__suppressClickUntil = Date.now() + 500;
                    cancel(e);
                    try { hit.focus.focus(); } catch (x) {}
                    setTimeout(function () { window.__pressKey('enter'); }, 60);
                }
                // Anything else: no command, the native click passes through.
            } catch (x) {}
        }, false);
    })(); } catch (e) {}
} catch (e) { } })();
