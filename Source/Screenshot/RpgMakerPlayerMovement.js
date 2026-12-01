/* RPG Maker MV/MZ derives player distance per frame from realMoveSpeed(). */
function createFusionRpgPlayerMovement(g) {
    "use strict";
    var offset = 0, target = null, original = null, replacement = null;
    function supported() {
        return !!(g.Game_Player && typeof g.Game_Player.prototype.realMoveSpeed === "function");
    }
    function reset() {
        offset = 0;
        if (target && target.realMoveSpeed === replacement) target.realMoveSpeed = original;
        target = original = replacement = null;
    }
    function set(value) {
        if (typeof value !== "number" || value !== Math.floor(value) || value < -2 || value > 4)
            throw Error("角色移速加值应为 -2 至 +4 的整数。");
        if (!value) { reset(); return; }
        if (!supported()) throw Error("游戏当前未提供角色移速。");
        if (!replacement) {
            target = g.Game_Player.prototype;
            original = target.realMoveSpeed;
            var previous = original;
            var wrapper = function() {
                var nativeSpeed = previous.apply(this, arguments);
                return wrapper === replacement && offset ? Math.max(1, Math.min(8, nativeSpeed + offset)) : nativeSpeed;
            };
            target.realMoveSpeed = wrapper;
            replacement = wrapper;
        }
        offset = value;
    }
    function descriptor() {
        return {key:"option:move", name:"移动速度加值 / Movement", type:"number", min:-2, max:4,
            canLock:false, read:function() { return offset; }, write:set};
    }
    return {supported:supported, descriptor:descriptor, reset:reset};
}
if (typeof window === "undefined" && typeof module !== "undefined") module.exports = createFusionRpgPlayerMovement;
