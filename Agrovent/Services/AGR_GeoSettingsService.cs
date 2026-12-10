using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agrovent.Services
{
    public sealed class GeoExportDestination
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
    }

    public sealed class GeoExportSettings
    {
        public string ActiveDestinationId { get; set; } = "Local";
        public List<GeoExportDestination> Destinations { get; set; } = new();
    }

    /// <summary>Пользовательские настройки GEO/DXF в %LocalAppData%\Agrovent\appsettings.json.</summary>
    public sealed class AGR_GeoSettingsService
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public string SettingsPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Agrovent", "appsettings.json");

        #region METHODS
        public GeoExportSettings Load()
        {
            GeoExportSettings? settings = null;
            if (File.Exists(SettingsPath))
            {
                try
                {
                    var root = JsonNode.Parse(File.ReadAllText(SettingsPath))?.AsObject();
                    if (root?["GeoExport"] != null)
                        settings = root["GeoExport"]!.Deserialize<GeoExportSettings>(JsonOptions);
                }
                catch (JsonException ex)
                {
                    throw new InvalidDataException($"Повреждён файл настроек {SettingsPath}: {ex.Message}");
                }
            }

            settings ??= new GeoExportSettings();
            EnsureDestination(settings, "Local", "Локально", GetDefaultLocalPath());
            EnsureDestination(settings, "Machine", "Станок", @"\\192.168.10.56\pdm");
            if (settings.Destinations.All(d => d.Id != settings.ActiveDestinationId))
                settings.ActiveDestinationId = "Local";
            return settings;
        }

        public GeoExportDestination GetActiveDestination()
        {
            var settings = Load();
            return settings.Destinations.Single(d => d.Id == settings.ActiveDestinationId);
        }

        public void Save(GeoExportSettings settings)
        {
            if (settings.Destinations.Count(d => d.Id == settings.ActiveDestinationId) != 1)
                throw new InvalidOperationException("Выберите ровно одну активную папку");
            foreach (var destination in settings.Destinations)
            {
                if (string.IsNullOrWhiteSpace(destination.Name) || string.IsNullOrWhiteSpace(destination.Path))
                    throw new InvalidOperationException("Название и путь каждой папки должны быть заполнены");
            }

            var root = File.Exists(SettingsPath)
                ? JsonNode.Parse(File.ReadAllText(SettingsPath))?.AsObject() ?? new JsonObject()
                : new JsonObject();
            root["GeoExport"] = JsonSerializer.SerializeToNode(settings, JsonOptions);
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var temp = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, root.ToJsonString(JsonOptions));
                File.Move(temp, SettingsPath, true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        private static void EnsureDestination(GeoExportSettings settings, string id, string name, string path)
        {
            var destination = settings.Destinations.FirstOrDefault(d => d.Id == id);
            if (destination == null)
                settings.Destinations.Add(new GeoExportDestination { Id = id, Name = name, Path = path });
            else
            {
                if (string.IsNullOrWhiteSpace(destination.Name)) destination.Name = name;
                if (string.IsNullOrWhiteSpace(destination.Path)) destination.Path = path;
            }
        }

        private static string GetDefaultLocalPath()
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrWhiteSpace(documents))
                documents = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(documents, "Agrovent", "GEO");
        }
        #endregion
    }
}
