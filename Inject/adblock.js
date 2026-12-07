/* adblock.js: strip YouTube's ads the way uBlock Origin's YouTube filters do,
 * adapted for the WP8.1 IE11/Trident WebView inside this app.
 *
 * YouTube's ads travel inside youtube.com's own JSON responses alongside the
 * video, so blocking ad servers alone is not enough. Like uBO's json-prune
 * scriptlet, this wraps JSON.parse (and Response.json / XHR.response where the
 * engine has them) so that ad fields (adPlacements, adSlots, playerAds, ...) and
 * sponsored list entries (adSlotRenderer, promotedSparklesWebRenderer, ...) are
 * deleted from every response before the leanback TV player reads them. What to
 * remove comes from filters.json (config.filters).
 *
 * Layers, in order:
 *   1. JSON prune of every parsed response (the core).
 *   2. Ad / tracking requests (doubleclick.net, googlesyndication.com, the IMA
 *      SDK, ...) are refused in JS by wrapping XMLHttpRequest.open/send (and
 *      fetch where present). WP8.1 WebView has no host-side request
 *      interception, so this is done from inside the page.
 *   3. If an ad plays anyway (the player gains the 'ad-showing' class), it is
 *      muted and run through at 16x until the real video starts.
 *   4. If YouTube then holds the real video back at 0:00 for several seconds
 *      (its answer to ad blockers on some videos) AND the video is genuinely
 *      stalled (playback time is not advancing), the video element's source
 *      is reloaded a limited number of times to try to land an ad-free
 *      session. The on-screen notice ALWAYS auto-hides after a few seconds —
 *      the old version never dismissed it because IE11 has no Element.remove().
 */
if (config.blockAds) (function () {
    var filters = config.filters || {};
    var keys = filters.pruneKeys || [];
    var items = filters.pruneItems || [];
    var blockUrls = filters.blockUrls || [];

    var keySet = Object.create(null);
    var itemSet = Object.create(null);
    keys.forEach(function (k) { keySet[k] = true; });
    items.forEach(function (k) { itemSet[k] = true; });

    /* ---- (1) JSON prune: delete ad fields from every parsed response ---- */
    var hasMarker = keys.length || items.length;
    // Most responses carry no ads; a quick scan of the raw text skips walking them.
    var marker = hasMarker ? new RegExp('"(' + keys.concat(items).map(function (k) {
        return k.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    }).join('|') + ')"') : null;

    var pending = 0;
    var reportTimer = 0;
    var adsRemovedAt = 0;

    function report(removed, skipped) {
        pending += removed;
        if (skipped) post('app.adblock', { removed: 0, skipped: 1 });
        if (!reportTimer && pending) {
            reportTimer = setTimeout(function () {
                post('app.adblock', { removed: pending, skipped: 0 });
                pending = 0;
                reportTimer = 0;
            }, 1000);
        }
    }

    function isAdItem(item) {
        if (!item || typeof item !== 'object' || Array.isArray(item)) return false;
        for (var k in item) if (itemSet[k] === true && hasOwn.call(item, k)) return true;
        return false;
    }

    function prune(node, depth) {
        if (!node || typeof node !== 'object' || depth > 100) return 0;
        var removed = 0;
        if (Array.isArray(node)) {
            for (var i = node.length - 1; i >= 0; i--) {
                if (isAdItem(node[i])) { node.splice(i, 1); removed++; }
                else removed += prune(node[i], depth + 1);
            }
        } else {
            for (var key in node) {
                if (!hasOwn.call(node, key)) continue;
                if (keySet[key] === true) { delete node[key]; removed++; }
                else removed += prune(node[key], depth + 1);
            }
        }
        return removed;
    }

    function clean(result) {
        try {
            var removed = prune(result, 0);
            if (removed) {
                report(removed, false);
                if (result.streamingData) adsRemovedAt = Date.now();
            }
        } catch (e) {
            log('ad filter failed: ' + e);
        }
        return result;
    }

    if (hasMarker) {
        // The TV app reads its responses as text and parses them with JSON.parse.
        wrapMethod(JSON, 'parse', function (parse) {
            return function (text) {
                var result = parse.apply(this, arguments);
                if (typeof text === 'string' && text.length > 64 && result && typeof result === 'object' && marker.test(text)) {
                    clean(result);
                }
                return result;
            };
        });
        // fetch(...).json() (Trident has no fetch/Response; these no-op there).
        if (window.Response) {
            wrapMethod(Response.prototype, 'json', function () {
                return function () { return this.text().then(function (text) { return JSON.parse(text); }); };
            });
        }
        var responseGetter = Object.getOwnPropertyDescriptor(XMLHttpRequest.prototype, 'response');
        if (responseGetter && responseGetter.get) {
            var getResponse = responseGetter.get;
            Object.defineProperty(XMLHttpRequest.prototype, 'response', {
                get: function () {
                    var result = getResponse.call(this);
                    return this.responseType === 'json' && result && typeof result === 'object' ? clean(result) : result;
                },
                configurable: true,
                enumerable: responseGetter.enumerable
            });
        }
    }

    /* ---- (2) JS URL block: refuse ad / tracking requests at the page level ----
     * WP8.1 WebView can't intercept network requests from C#, so we block them
     * inside the page: open() flags the URL, send() aborts without touching the
     * network. The IMA ad SDK and tracking beacons thus fail to load.
     * Relative URLs ("/api/stats/ads?...") are resolved against the current
     * origin first, otherwise the pattern list (which carries a scheme) never
     * matches them. */
    if (blockUrls.length) {
        var patterns = blockUrls.map(function (p) {
            // "*://*.doubleclick.net/*" -> /^.*:\/\/.*\.doubleclick\.net\/.*$/
            var re = p.replace(/[.+?^${}()|[\]\\]/g, '\\$&')  // escape specials (leave *)
                      .replace(/\*/g, '.*');                   // * -> .*
            return new RegExp('^' + re + '$');
        });
        function blocked(url) {
            if (!url) return false;
            var u = String(url);
            if (u.charAt(0) === '/') {
                try { u = window.location.protocol + '//' + window.location.host + u; }
                catch (e) {}
            }
            for (var i = 0; i < patterns.length; i++) if (patterns[i].test(u)) return true;
            return false;
        }
        wrapMethod(XMLHttpRequest.prototype, 'open', function (open) {
            return function (method, url) {
                try { this.__adBlocked = blocked(url); } catch (e) { this.__adBlocked = false; }
                if (this.__adBlocked) log('blocked ad request: ' + url);
                return open.apply(this, arguments);
            };
        });
        wrapMethod(XMLHttpRequest.prototype, 'send', function (send) {
            return function () {
                if (this.__adBlocked) {
                    var self = this;
                    // Abort on the next tick so the SDK sees a failed/aborted XHR
                    // rather than a thrown exception it may not expect.
                    setTimeout(function () {
                        try { if (typeof self.abort === 'function') self.abort(); } catch (e) {}
                    }, 0);
                    return;
                }
                return send.apply(this, arguments);
            };
        });
        if (window.fetch) {
            wrapMethod(window, 'fetch', function (fetch) {
                return function (input, init) {
                    var url = typeof input === 'string' ? input : (input && input.url);
                    if (blocked(url)) {
                        log('blocked ad fetch: ' + url);
                        return Promise.reject(new Error('Blocked by ad filter'));
                    }
                    return fetch.apply(this, arguments);
                };
            });
        }
    }

    if (!isTop) return;

    /* ---- (3)/(4) Safety nets: speed through ads; reload only if truly stalled ---- */
    var notice = null;
    var noticeHideTimer = 0;
    var stuckSince = 0;
    var reloadAttempts = 0;
    var skipping = null;
    // Playback stall detection: reload only when currentTime stops advancing.
    var lastCurrentTime = -1;
    var lastTimeChange = 0;

    var NOTICE_MS = 6000; // every notice auto-hides after this long

    function showNotice(text) {
        if (!document.body) return;
        if (!notice) {
            notice = document.createElement('div');
            notice.style.cssText = 'position:fixed;left:5vw;bottom:7vh;max-width:60vw;padding:1.2vh 1.6vw;' +
                'border-radius:1vh;background:rgba(15,15,15,.85);color:#fff;font:500 2.2vh/1.4 Roboto,Arial,sans-serif;' +
                'z-index:2147483647;pointer-events:none;display:none';
            document.body.appendChild(notice);
        }
        notice.textContent = text;
        showEl(notice);
        if (noticeHideTimer) clearTimeout(noticeHideTimer);
        noticeHideTimer = setTimeout(function () {
            hideEl(notice);
            noticeHideTimer = 0;
        }, NOTICE_MS);
    }

    setInterval(function () {
        // Don't burn CPU while the app is hidden.
        if (document.hidden === true) return;

        var player = document.querySelector('.html5-video-player');
        var video = player && player.querySelector('video');
        var showing = !!video && player.classList.contains('ad-showing');

        // Track whether playback time is actually advancing (for the stall test).
        if (video) {
            var t = video.currentTime || 0;
            if (Math.abs(t - lastCurrentTime) > 0.2) {
                lastCurrentTime = t;
                lastTimeChange = Date.now();
            }
        }

        // "Stuck": the ad was pruned but YouTube holds the real video at 0:00
        // (its server-side response to ad blockers) AND time is not advancing.
        var recentlyPruned = Date.now() - adsRemovedAt < 90000;
        var stalled = Date.now() - lastTimeChange > 2500;
        var stuck = !!video && !showing && !video.paused && video.currentTime < 0.3 &&
            recentlyPruned && stalled;
        if (!stuck) stuckSince = 0;
        else if (!stuckSince) stuckSince = Date.now();

        if (stuck && Date.now() - stuckSince > 4000) {
            showNotice('Ad blocked. If the video stays stuck at 0:00, its source reloads.');
        }
        // (notices use plain ASCII so they survive any encoding path)

        // Reload-the-video fallback: if held back ~8s with a real (non-MSE) src,
        // reload the source a limited number of times to try to land an
        // ad-free session. MSE/blob sources are never touched (load() would
        // break the player); attempts are bounded so it can't loop forever.
        if (stuck && Date.now() - stuckSince > 8000 && reloadAttempts < 3) {
            var src = video.currentSrc || video.src || '';
            if (/^https?:/i.test(src)) {
                reloadAttempts++;
                stuckSince = Date.now();
                lastTimeChange = Date.now(); // give the reload time to start
                log('video held back after ad block; reloading source (attempt ' + reloadAttempts + ')');
                showNotice('Ad blocked - reloading the video (attempt ' + reloadAttempts + ' of 3)...');
                try { video.load(); video.play(); } catch (e) {}
            } else {
                // MSE/blob source: reloading the element would break playback;
                // stop retrying and let the notice explain the wait, then hide.
                reloadAttempts = 3;
            }
        }

        // Speed-through: an ad slipped past the prune. Mute + 16x until it ends.
        if (showing) {
            if (!skipping || skipping.video !== video) {
                skipping = { video: video, muted: video.muted, rate: video.playbackRate === 16 ? 1 : video.playbackRate };
                report(0, true);
                showNotice('Ad blocked - speeding through it...');
                log('an ad got through the filters; speeding through it');
            }
            if (!video.muted) video.muted = true;
            if (video.playbackRate !== 16) video.playbackRate = 16;
        } else if (skipping) {
            try {
                skipping.video.muted = skipping.muted;
                skipping.video.playbackRate = skipping.rate;
            } catch (e) {}
            skipping = null;
            reloadAttempts = 0; // a fresh video gets a fresh reload budget
        }
    }, 250);
})();
