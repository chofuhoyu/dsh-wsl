using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace DshWslTray;

internal sealed partial class Settings
{
    public string? Distro { get; set; }
    public int Port { get; set; } = 3080;
    public string Profile { get; set; } = "web";
    public string? Workspace { get; set; }
    public bool AutoUpdateOnStart { get; set; } = true;

    [JsonIgnore]
    public string FilePath { get; private set; } = DefaultPath;

    [JsonIgnore]
    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "dsh-wsl");

    [JsonIgnore]
    public static string DefaultPath => Path.Combine(DataDirectory, "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Settings Load()
    {
        var path = DefaultPath;
        Settings settings;
        try
        {
            Directory.CreateDirectory(DataDirectory);
            if (File.Exists(path))
            {
                settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), JsonOptions) ?? new Settings();
            }
            else
            {
                settings = new Settings();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Unable to read settings; using defaults: " + ex.Message);
            settings = new Settings();
        }

        settings.FilePath = path;
        settings.Normalize();
        if (!File.Exists(path))
        {
            try
            {
                settings.Save();
            }
            catch (Exception ex)
            {
                Log.Warn("Unable to write default settings: " + ex.Message);
            }
        }
        return settings;
    }

    public void Normalize()
    {
        Distro = string.IsNullOrWhiteSpace(Distro) ? null : Distro.Trim();
        Workspace = string.IsNullOrWhiteSpace(Workspace) ? null : Workspace.Trim();
        if (Port is < 1 or > 65535)
        {
            Port = 3080;
        }
        if (string.IsNullOrWhiteSpace(Profile)
            || !ProfileRegex().IsMatch(Profile)
            || Profile.Equals("desktop", StringComparison.OrdinalIgnoreCase))
        {
            Profile = "web";
        }
    }

    public void Save()
    {
        Normalize();
        Directory.CreateDirectory(DataDirectory);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProfileRegex();
}
