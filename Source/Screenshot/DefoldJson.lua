-- Prefer the native decoder. A Lua implementation supplied by the host can
-- itself depend on shadowed globals, so keep a private fallback for that case.
if not rawget(_G, '__fusion_defold_133') then
    local decoder = type(json) == 'table' and json.decode
    local fallback
    json = { decode = function(value)
        if decoder then
            local ok, result = pcall(decoder, value)
            if ok then return result end
        end
        if not fallback then
            fallback = (function()
-- FUSION_JSON
            end)().decode
        end
        return fallback(value)
    end }
end
