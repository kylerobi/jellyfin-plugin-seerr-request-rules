// Shows people why a season they requested was declined, and what to watch first. The words come from the server and are
// the same as in the email. Added to Jellyfin's web page by the Seerr Request Rules plugin.
(function () {
    'use strict';
    if (window.seerrRequestRules) { return; }
    window.seerrRequestRules = true;

    var waiting = [];
    var dialog = null;
    var last = 0;
    var retry = null;

    function person() {
        try { return window.ApiClient && window.ApiClient.accessToken() ? window.ApiClient.getCurrentUserId() : null; } catch (e) { return null; }
    }

    function call(method, path, body) {
        var request = { type: method, url: window.ApiClient.getUrl('SeerrRequestRules/' + path) };
        if (method === 'GET' || !body) { request.dataType = 'json'; }
        if (body) { request.contentType = 'application/json'; request.data = JSON.stringify(body); }
        return window.ApiClient.ajax(request);
    }

    function look(requested) {
        var who = person();
        if (!who) { return; }
        last = Date.now();
        call(requested ? 'POST' : 'GET', 'Declined').then(function (list) {
            if (person() !== who || !Array.isArray(list)) { return; }
            list.forEach(function (n) {
                n.who = who;
                if (!waiting.some(function (w) { return w.Id === n.Id; })) { waiting.push(n); }
            });
            show();
        }).catch(function () { });
    }

    // Not over a video that is playing: it waits until that is closed.
    function watching() {
        return Array.prototype.some.call(document.querySelectorAll('video'), function (v) { return !v.paused && !v.ended && !v.muted; })
            || !!document.querySelector('.videoPlayerContainer:not(.hide)');
    }

    function add(parent, tag, text, css) {
        var node = document.createElement(tag);
        if (text) { node.textContent = text; }
        if (css) { node.style.cssText = css; }
        parent.appendChild(node);
        return node;
    }

    function show() {
        clearTimeout(retry);
        waiting = waiting.filter(function (n) { return n.who === person(); });
        if (!waiting.length || dialog) { return; }
        if (watching()) { retry = setTimeout(show, 5000); return; }
        var now = waiting;
        waiting = [];
        var box = document.createElement('dialog');
        dialog = box;
        box.id = 'srrDeclined';
        box.setAttribute('aria-labelledby', 'srrDeclinedTitle');
        box.style.cssText = 'box-sizing:border-box;width:min(32em,calc(100vw - 2em));max-height:80vh;overflow:auto;padding:1.5em;border:0;border-radius:1.2rem;background:#202020;color:#fff;font:inherit;line-height:1.5;box-shadow:0 1em 3em rgba(0,0,0,.6)';
        add(box, 'h2', now.length === 1 ? 'Request declined for now' : 'Requests declined for now', 'margin:0 0 .6em;font-size:1.3em;font-weight:600').id = 'srrDeclinedTitle';
        now.forEach(function (n, i) {
            var part = add(box, 'div', '', i ? 'margin-top:1em;padding-top:1em;border-top:1px solid rgba(255,255,255,.15)' : '');
            // Titles come from outside, so everything is set as text.
            var first = add(part, 'p', '', 'margin:0 0 .7em');
            first.appendChild(document.createTextNode(n.Before));
            add(first, 'b', n.Title);
            first.appendChild(document.createTextNode(n.After));
            n.More.forEach(function (line) { add(part, 'p', line, 'margin:0 0 .7em'); });
        });
        var ok = add(add(box, 'div', '', 'display:flex;justify-content:flex-end;margin-top:1.2em'), 'button', 'OK');
        ok.type = 'button';
        ok.className = 'raised button-submit emby-button';
        ok.style.cssText = 'margin:0;min-width:7em;justify-content:center';
        ok.addEventListener('click', function () { box.close(); });
        // Keys stay here: Jellyfin and other add-ons would act on them on the page behind it.
        box.addEventListener('keydown', function (e) { e.stopPropagation(); });
        box.addEventListener('close', function () {
            box.remove();
            dialog = null;
            call('POST', 'Declined/Seen', now.map(function (n) { return n.Id; })).catch(function () { });
            show();
        });
        document.body.appendChild(box);
        box.showModal();
        ok.focus();
    }

    // --- requests made on this page, by Jellyfin Enhanced, Network Pages or anything else ---

    function isRequest(method, url) {
        if (String(method || 'GET').toUpperCase() !== 'POST') { return false; }
        try {
            var to = new URL(url, location.href);
            return to.origin === new URL(window.ApiClient ? window.ApiClient.serverAddress() : location.href, location.href).origin
                && /\/requests?(\/|$)/i.test(to.pathname) && !/\/(AccountRequests|SeerrRequestRules)\//i.test(to.pathname);
        } catch (e) { return false; }
    }
    function requested() { setTimeout(function () { look(true); }, 0); }

    var plainFetch = window.fetch;
    if (plainFetch) {
        window.fetch = function (input, init) {
            var answer = plainFetch.apply(this, arguments);
            try {
                var url = input && typeof input === 'object' && 'url' in input ? input.url : input;
                if (isRequest((init && init.method) || (input && input.method), url)) {
                    answer.then(function (r) { if (r.ok) { requested(); } }, function () { });
                }
            } catch (e) { /* only ever watches */ }
            return answer;
        };
    }
    var open = XMLHttpRequest.prototype.open;
    XMLHttpRequest.prototype.open = function (method, url) {
        try {
            if (isRequest(method, url)) {
                this.addEventListener('load', function () { if (this.status >= 200 && this.status < 300) { requested(); } });
            }
        } catch (e) { /* only ever watches */ }
        return open.apply(this, arguments);
    };

    // --- requests made elsewhere, such as in Seerr itself: shown the next time they are here ---

    function sometimes() { if (document.visibilityState !== 'hidden' && Date.now() - last > 60000) { look(false); } }
    document.addEventListener('viewshow', sometimes);
    document.addEventListener('visibilitychange', sometimes);
    var tries = 0;
    var start = setInterval(function () {
        if (person()) { clearInterval(start); sometimes(); } else if (++tries > 120) { clearInterval(start); }
    }, 1000);
})();
