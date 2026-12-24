-- Preserve the runtime functions used by callbacks even if game globals change.
local type, tostring, tonumber, pairs, ipairs, next, pcall, xpcall, select, unpack = type, tostring, tonumber, pairs, ipairs, next, pcall, xpcall, select, unpack
local string, table, math, json, io, os, assert, error, rawget, rawset, setmetatable, getmetatable = string, table, math, json, io, os, assert, error, rawget, rawset, setmetatable, getmetatable
