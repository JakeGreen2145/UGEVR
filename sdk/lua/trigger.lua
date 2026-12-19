-- Independent read-only action observer. No pose or settings access.
local peak = 0
return function(read)
    if read("event") == "sample" then
        if read("trigger") > peak then peak = read("trigger") end
    else
        peak = 0
    end
    return peak
end
