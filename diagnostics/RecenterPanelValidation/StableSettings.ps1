# Canonicalize the stable settings. SteamVR persists these specific UI and
# machine observations in the private file. The driver and runtime policy
# sections remain subject to comparison.
function Get-PanelStableSettings($Settings) {
    $mutableSections = @('DesktopUI','GpuSpeed','LastKnown')
    $mutableSteamVR = @('guidedTourPopup_steam-library','guidedTourPopup_steam-playspace',
        'guidedTourPopup_steamframe-quick-access-menu','installID','lastVersionNotice','lastVersionNoticeDate')
    $stable = [ordered]@{}
    foreach ($section in $Settings.PSObject.Properties | Sort-Object Name) {
        if ($section.Name -cin $mutableSections) { continue }
        if ($section.Value -isnot [pscustomobject]) { throw "Expected settings object $($section.Name)" }
        $values = [ordered]@{}
        foreach ($property in $section.Value.PSObject.Properties | Sort-Object Name) {
            if ($section.Name -ceq 'steamvr' -and $property.Name -cin $mutableSteamVR) { continue }
            if ($property.Value -isnot [string] -and $property.Value -isnot [bool] -and
                $property.Value -isnot [long] -and $property.Value -isnot [int] -and
                $property.Value -isnot [double]) { throw "Unexpected setting value $($property.Name)" }
            $values[$property.Name] = $property.Value
        }
        $stable[$section.Name] = $values
    }
    return (ConvertTo-Json -InputObject $stable -Compress -Depth 10)
}
