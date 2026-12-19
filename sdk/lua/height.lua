-- Change in head height since activation, in tracking metres.
local initial
return function(read_head)
    local x, y = read_head()
    initial = initial or y
    return y - initial
end
