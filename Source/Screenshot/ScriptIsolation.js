// Capture intrinsics once. Never assign to the game's global variables.
;(function (root) {
    var Object = ({}).constructor, Array = [].constructor, String = ''.constructor,
        Number = (0).constructor, Boolean = true.constructor, RegExp = /./.constructor;
    var JSON = root.JSON, Math = root.Math, Date = root.Date, Map = root.Map, Set = root.Set,
        WeakMap = root.WeakMap, WeakSet = root.WeakSet, Promise = root.Promise,
        parseInt = root.parseInt, parseFloat = root.parseFloat, isFinite = root.isFinite,
        isNaN = root.isNaN, Error = root.Error, TypeError = root.TypeError;
    // Some hosts run game code before loading plug-ins. If it replaced a
    // built-in, borrow only the missing intrinsics from an empty local realm.
    // No URL, scripts or game globals are copied into that realm.
    var doc = root.document, frame;
    if (doc && doc.documentElement && (!JSON || typeof JSON.parse !== "function" ||
            !Math || typeof Math.floor !== "function" || typeof Date !== "function" ||
            typeof Map !== "function" || typeof Set !== "function" ||
            typeof WeakMap !== "function" || typeof Promise !== "function")) {
        try {
            frame = doc.createElement("iframe");
            frame.hidden = true;
            doc.documentElement.appendChild(frame);
            var clean = frame.contentWindow;
            if (!JSON || typeof JSON.parse !== "function") JSON = clean.JSON;
            if (!Math || typeof Math.floor !== "function") Math = clean.Math;
            if (typeof Date !== "function") Date = clean.Date;
            if (typeof Map !== "function") Map = clean.Map;
            if (typeof Set !== "function") Set = clean.Set;
            if (typeof WeakMap !== "function") WeakMap = clean.WeakMap;
            if (typeof Promise !== "function") Promise = clean.Promise;
        } catch (unavailable) {
            // A restricted host can still support routes not using that API.
        } finally {
            if (frame && frame.parentNode) frame.parentNode.removeChild(frame);
        }
    }
/* FUSION_COMPONENT */
}).call(this, typeof window === 'object' ? window : this);
