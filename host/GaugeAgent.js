// OpenGlass. Runs only in the simulator's VCockpit instrument document.
// The host supplies integers and a fresh, random four-color signature.
// No script, URL, selector or simulator command is supplied by a viewer.
(function (phase, width, height, x, y, colors, previous) {
    "use strict";
    if (location.href.toLowerCase() !== "coui://html_ui/pages/vcockpit/core/vcockpit.html" ||
        innerWidth !== width || innerHeight !== height || !document.body ||
        x < 0 || y < 0 || x >= width || y >= height) return 0;
    var name = "og-touch-" + colors.join("-");
    var mark = document.getElementById(name);
    function remove() {
        if (mark && mark.parentNode) mark.parentNode.removeChild(mark);
    }
    // Only instrument declarations can identify a page across flights.
    // Never use a document number, DOM order, pixels, or a generated element ID.
    function instrument() {
        try {
            var title = SimVar.GetSimVarValue("TITLE", "string").trim();
            if (!title || title.length > 128) return 1;
            var nodes = document.querySelectorAll("wasm-sim-canvas, [instrument-url], [gauge-name], [wasm-gauge], [url]");
            var parts = [];
            if (typeof BaseInstrument !== "undefined" && document.body.getElementsByTagName) {
                var all = document.body.getElementsByTagName("*");
                for (var j = 0; j < all.length && j < 8192; j++) {
                    if (!(all[j] instanceof BaseInstrument)) continue;
                    var declared = all[j].instrumentIdentifier || all[j].templateID;
                    if (typeof declared === "string" && declared.trim())
                        parts.push(["instrument", declared.trim(), Number(all[j].instrumentIndex) || 0]);
                }
            }
            for (var n = 0; n < nodes.length && n < 64; n++) {
                var node = nodes[n];
                var wasm = node.tagName === "WASM-SIM-CANVAS";
                var value = node.getAttribute("instrument-url") || node.getAttribute("gauge-name") ||
                    node.getAttribute("wasm-gauge") || (wasm && (node.getAttribute("gauge") ||
                    node.getAttribute("name") || node.gaugeName)) || node.getAttribute("url");
                if (typeof value !== "string" || !value.trim() || value.length > 512) continue;
                if (!wasm && !node.hasAttribute("instrument-url") && !node.hasAttribute("gauge-name") &&
                    !node.hasAttribute("wasm-gauge") && !/\.html?(\?|$)/i.test(value)) continue;
                parts.push([node.tagName, value.trim()]);
            }
            if (parts.length && nodes.length <= 64) {
                var result = JSON.stringify([title, parts.sort()]);
                if (result.length <= 2048) return result;
            }
        } catch (_) {}
        return 1; // Regular in-session recovery still works without a name.
    }
    // OpenGlass 0.3.2. A verified desktop source can follow a replacement
    // GPU texture only in this same document, with its original canvases.
    // One in-memory nonce per page. Never store it in a profile or viewer.
    if (phase === 6 || phase === 7) {
        var canvases = document.querySelectorAll("wasm-sim-canvas");
        var token = (phase === 6 ? colors : previous).join("-") + "/" + canvases.length;
        if (phase === 6) {
            if (!mark || !mark.__ogProbe || Date.now() > mark.__ogExpiry) return 0;
            document.body.__ogSource = token;
            for (var j = 0; j < canvases.length; j++) canvases[j].__ogSource = token + "/" + j;
            remove();
            return 1;
        }
        if (document.body.__ogSource !== token) return 0;
        for (var k = 0; k < canvases.length; k++)
            if (canvases[k].__ogSource !== token + "/" + k) return 0;
    }
    if (phase === 0 || phase === 5 || phase === 7) {
        if (mark) return 0;
        mark = document.createElement("div");
        mark.id = name;
        mark.style.cssText = "position:fixed;left:1px;top:1px;width:8px;height:2px;pointer-events:none;z-index:2147483647;";
        mark.__ogProbe = phase !== 0;
        if (mark.__ogProbe) mark.style.left = "11px";
        for (var i = 0; i < 4; i++) {
            var tile = document.createElement("div");
            tile.style.cssText = "position:absolute;top:0;width:2px;height:2px;left:" + i * 2 +
                "px;background:rgb(" + colors.slice(i * 3, i * 3 + 3).join(",") + ");";
            mark.appendChild(tile);
        }
        // Remove even on a connection loss, aircraft switch or cancelled tap.
        mark.__ogExpiry = Date.now() + 1800;
        setTimeout(function expire() {
            if (!mark.parentNode) return;
            var remaining = mark.__ogExpiry - Date.now();
            if (remaining > 0) setTimeout(expire, remaining + 50);
            else remove();
        }, 1850);
        document.body.appendChild(mark);
        return phase === 5 ? instrument() : 1;
    }
    if (!mark) return 0;
    if (phase === 3) { remove(); return 1; }
    if (mark.__ogProbe) return 0;
    if (Date.now() > mark.__ogExpiry) { remove(); return 0; }
    // Hide the tag before hit testing, even on older Coherent builds.
    mark.style.visibility = "hidden";
    var node = document.elementFromPoint(x, y);
    if (!node || node === document.body || node === document.documentElement) return 0;
    var canvas = node;
    while (canvas && canvas.tagName !== "WASM-SIM-CANVAS") canvas = canvas.parentElement;
    var target = canvas || node;
    function emit(type, buttons) {
        var e = new MouseEvent(type, {bubbles:true, cancelable:true, view:window,
            clientX:x, clientY:y, screenX:x, screenY:y, button:0, buttons:buttons,
            detail:type === "mousemove" ? 0 : 1});
        target.dispatchEvent(e);
    }
    // Motion is restricted to the instrument canvas. Never synthesize
    // button, focus or enter events on a pass across the panel.
    if (phase === 4) {
        if (!canvas || mark.__ogTarget) return 0;
        // Keep only the hidden tag alive during continuous movement.
        // The host periodically requires another image match.
        mark.__ogExpiry = Date.now() + 1800;
        emit("mousemove", 0);
        return 1;
    }
    if (phase === 1) {
        mark.__ogTarget = target;
        emit("mouseover", 0);
        emit("mousemove", 0);
        return 1;
    }
    if (phase !== 2 || target !== mark.__ogTarget) return 0;
    remove();
    // Schedule release in the same document. A viewer disconnect cannot
    // leave a pressed button. Never issue an OS click or retry an input.
    emit("mousedown", 1);
    setTimeout(function () {
        emit("mouseup", 0);
        if (document.body.contains(target)) emit("click", 0);
    }, 90);
    return 1;
})
