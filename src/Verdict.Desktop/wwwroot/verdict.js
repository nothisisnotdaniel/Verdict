// Copies the own peer card (the only text the page puts on the clipboard).
window.verdictCopy = function (text) {
    return navigator.clipboard.writeText(text);
};

// Applies a theme (docs/themes.md): null removes the theme sheet, so app.css applies; otherwise {light, dark}, each
// {root, sidebar} mapping a token name to a colour. Names and values are checked again here, and one constructed
// stylesheet is adopted after app.css: no inline style, so the CSP stays as it is.
window.verdictTheme = (function () {
    var namePattern = /^--[a-z0-9-]+$/;
    var valuePattern = /^#[0-9a-f]{6}([0-9a-f]{2})?$/;
    // The one theme sheet, kept across calls: each call drops it from adoptedStyleSheets by identity, so other
    // adopted sheets stay and the theme sheet is always last, after app.css.
    var sheet = null;

    function block(selector, map) {
        var lines = [];
        if (map && typeof map === "object") {
            Object.keys(map).forEach(function (name) {
                var value = map[name];
                if (Object.prototype.hasOwnProperty.call(map, name) && namePattern.test(name)
                    && typeof value === "string" && valuePattern.test(value)) {
                    lines.push(name + ": " + value + ";");
                }
            });
        }

        return lines.length === 0 ? "" : selector + " {\n" + lines.join("\n") + "\n}\n";
    }

    function mode(tokens) {
        if (!tokens || typeof tokens !== "object") {
            return "";
        }

        return block(":root", tokens.root) + block("aside.sidebar", tokens.sidebar);
    }

    return function (theme) {
        var others = document.adoptedStyleSheets.filter(function (one) { return one !== sheet; });
        if (theme === null || theme === undefined || typeof theme !== "object") {
            document.adoptedStyleSheets = others;
            return;
        }

        if (sheet === null) {
            sheet = new CSSStyleSheet();
        }

        var dark = mode(theme.dark);
        sheet.replaceSync(mode(theme.light)
            + (dark === "" ? "" : "@media (prefers-color-scheme: dark) {\n" + dark + "}\n"));
        document.adoptedStyleSheets = others.concat([sheet]);
    };
})();
