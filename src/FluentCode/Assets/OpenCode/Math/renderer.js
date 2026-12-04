"use strict";

// This is the complete bundle; no autoload, require, HTML or user-defined extensions.
window.MathJax = {
    startup: { typeset: false },
    svg: { fontCache: "none" },
    tex: { packages: ["base", "ams", "cancel"], maxBuffer: 8192, maxMacros: 1000 }
};

function ex(value) {
    if (value === "0" || value === "0px") return 0;
    return value && /^-?\d+(?:\.\d+)?ex$/.test(value) ? Number(value.slice(0, -2)) : NaN;
}

window.renderMathBatch = async function (items, token) {
    const results = [];
    try {
        await MathJax.startup.promise;
        for (const { tex, display } of items.slice(0, 32)) {
            try {
                if (typeof tex !== "string" || !tex.length || tex.length > 8192) throw Error();
                MathJax.texReset();
                const node = await MathJax.tex2svgPromise(tex, { display: !!display, em: 16, ex: 16 * 0.442 });
                if (node.querySelector('[data-mml-node="merror"], [data-mjx-error]')) throw Error();
                const svg = node.querySelector("svg");
                const widthEx = ex(svg.getAttribute("width"));
                const heightEx = ex(svg.getAttribute("height"));
                const verticalAlignEx = ex(svg.style.verticalAlign);
                if (!(widthEx > 0 && heightEx > 0 && Number.isFinite(verticalAlignEx))) throw Error();
                const xml = new XMLSerializer().serializeToString(svg);
                results.push(xml.length <= 262144 ? { svg: xml, widthEx, heightEx, verticalAlignEx } : null);
            } catch {
                results.push(null);
            }
        }
        window.chrome.webview.postMessage({ token, results });
    } catch {
        window.chrome.webview.postMessage({ token, results: null });
    }
};
