-- The previous offer must fail even when the same script receives a new leaf.
local previous
return function(follow, side, x, y, z, qx, qy, qz, qw)
    if previous and previous() then return -1 end
    previous = follow
    if side ~= "right" or y < 0 then return 0 end
    if not follow() or follow() then return -1 end
    return 1
end
