using UGEVR.Controller;

namespace UGEVR.Frontend;

internal static class DesktopProfileEdit
{
    internal static string Label(ProfileSetting setting) =>
        (setting.Apply == ApplyRequirement.Live ? "Live (applies immediately)" : "Requires game restart") + " · " + setting.Name;

    internal static string SaveEffect(ProfileSetting setting) =>
        setting.Apply == ApplyRequirement.Live
            ? "Saving sends no injector command. Review and apply separately to change a running session."
            : "Requires game restart. The saved value is for the next launch.";

    internal static string Saved(ProfileSetting setting, string value) =>
        $"Saved {setting.Name} = {value}. " + SaveEffect(setting);
}
