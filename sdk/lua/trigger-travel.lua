-- Illustrate a signed position on a virtual 100 mm slider.
-- The host clears its display on revocation, when Lua can no longer run.
return function(read, settings)
    if read("event") ~= "sample" then return 0 end
    local travel_mm = read("trigger") * 100 * settings.gain_percent / 100
    if settings.invert then travel_mm = -travel_mm end
    return settings.offset_mm + travel_mm
end
