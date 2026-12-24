/* Short captions on controls with an explicit menu role. All keys and
 * translations come from the current game and translation profile. */
function fusionMenuParts(source, exact) {
    if (typeof source !== "string" || source.length > 80 || source.length < 3) return null;
    var pattern;
    try { pattern = new RegExp("[\\p{L}][\\p{L}\\p{M}]*", "gu"); }
    catch (_) { pattern = /[A-Za-z]+/g; }
    var words = [], match;
    while ((match = pattern.exec(source)) !== null) {
        words.push({ text: match[0], start: match.index, end: pattern.lastIndex });
        if (words.length > 6) return null;
    }
    if (words.length < 2) return null;
    var output = "", pos = 0, changed = false, complete = true;
    for (var i = 0; i < words.length;) {
        var gap = source.slice(pos, words[i].start);
        if (!/^[ 0-9()（）:+%—–-]*$/.test(gap)) return null;
        // A multiword name might use a different sense of a stored command
        // word. Split on a bare space only when the next token is marked.
        var next = words[i].text;
        if (i && !gap.trim() && !(next.length >= 2 && next.length <= 6 &&
            next === next.toUpperCase() && next !== next.toLowerCase())) return null;
        output += gap;
        var chosen = i, target, phrase = "";
        for (var j = i; j < words.length; j++) {
            if (j > i && source.slice(words[j-1].end, words[j].start) !== " ") break;
            phrase = source.slice(words[i].start, words[j].end);
            var known = exact(phrase);
            if (typeof known === "string" && known.trim()) { target = known; chosen = j; }
        }
        if (target === undefined) { output += words[i].text; complete = false; }
        else {
            output += target;
            changed = changed || target !== source.slice(words[i].start, words[chosen].end);
        }
        pos = words[chosen].end;
        i = chosen + 1;
        target = undefined;
    }
    var tail = source.slice(pos);
    return changed && /^[ 0-9()（）:+%—–-]*$/.test(tail) ? { value: output + tail, complete: complete } : null;
}
