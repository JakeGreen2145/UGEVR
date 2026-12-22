using UGEVR.Controller;

namespace UGEVR.Frontend;

internal sealed record DisplayPreferences(string Spacing = "compact", string Labels = "short")
{
    static string FilePath(string name = "preferences.yaml")
    {
        var directory = Environment.GetEnvironmentVariable("UGEVR_FRONTEND_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UGEVR", "Frontend");
        if (!Path.IsPathFullyQualified(directory))
            throw new IOException("An absolute frontend preferences directory is required.");
        return Path.Combine(Path.GetFullPath(directory), name);
    }

    static DisplayPreferences Validate(string? spacing, string? labels)
    {
        if (spacing is not ("compact" or "spacious") || labels is not ("short" or "expanded"))
            throw new FormatException("Choose compact or spacious spacing and short or expanded labels.");
        return new(spacing, labels);
    }

    static DisplayPreferences? Read(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing a linked preferences file.");
            var values = FlatYaml.Read(path);
            if (values.Count != 3 || values.GetValueOrDefault("schema_version") != "1")
                throw new FormatException("Unsupported preferences schema or fields.");
            return Validate(values.GetValueOrDefault("spacing"), values.GetValueOrDefault("labels"));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static DisplayPreferences Load() => Read(FilePath()) ?? new();

    internal static bool LoadLargerDesktopText()
    {
        try
        {
            var path = FilePath("desktop-text.yaml");
            ProfileStore.CheckPath(path);
            var values = FlatYaml.Read(path);
            return values.Count == 2 && values.GetValueOrDefault("schema_version") == "1" &&
                values.GetValueOrDefault("text_size") == "larger";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or
                                       System.Text.Json.JsonException or ArgumentException)
        {
            return false;
        }
    }

    internal static void SaveDesktopText(bool larger)
    {
        var path = FilePath("desktop-text.yaml");
        ProfileStore.CheckPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ProfileStore.CheckPath(path + ".lock");
        using var lease = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        FlatYaml.Write(path, new() { ["schema_version"] = "1", ["text_size"] = larger ? "larger" : "default" });
    }

    public static void Manage(string[] args)
    {
        DisplayPreferences? desired = args switch
        {
            ["preferences", "show"] => null,
            ["preferences", "reset"] => new(),
            ["preferences", "save", var spacing, var labels] => Validate(spacing, labels),
            _ => throw new FormatException("Use preferences show | reset | save compact|spacious short|expanded")
        };
        var path = FilePath();
        var existing = Read(path);
        if (desired != null && !(args[1] == "reset" && existing == null))
        {
            var folder = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Refusing a linked preferences directory.");
            using var lease = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 1, FileOptions.DeleteOnClose);
            if (Read(path) != existing)
                throw new IOException("Preferences changed. Review the current settings and try again.");
            FlatYaml.Write(path, new() { ["schema_version"] = "1", ["spacing"] = desired.Spacing, ["labels"] = desired.Labels });
            existing = desired;
        }
        var settings = existing ?? new();
        Console.WriteLine(existing == null ? "Using built-in defaults." : "Using saved preferences.");
        Console.WriteLine($"Spacing  {settings.Spacing}\nLabels   {settings.Labels}");
    }

    public void Field(string label, string value, string? expanded = null)
    {
        if (Labels == "expanded")
            Console.WriteLine($"{expanded ?? label}  {value}");
        else
            Console.WriteLine(label.PadRight(Math.Max(14, label.Length + 1)) + value);
        if (Spacing == "spacious") Console.WriteLine();
    }
}
