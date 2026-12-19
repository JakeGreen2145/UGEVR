-- Display an adjusted trigger value. Cancellation always clears the display.
return function(read, settings)
    if read("event") ~= "sample" then return 0 end
    local value = read("trigger") * settings.gain_percent / 100
    if settings.invert then value = -value end
    return value
end
