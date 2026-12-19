-- Apply the operator's profile settings to tracking height in metres.
return function(read_head, settings)
    local x, y = read_head()
    local direction = settings.invert and -1 or 1
    return direction * y * settings.gain_percent / 100 + settings.offset_mm / 1000
end
