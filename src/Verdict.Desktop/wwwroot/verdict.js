// Copies the own peer card (the only text the page puts on the clipboard).
window.verdictCopy = function (text) {
    return navigator.clipboard.writeText(text);
};
