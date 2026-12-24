using System.Text.Encodings.Web;
using System.Text.Json;
using ModerBox.Thermal.Models;

namespace ModerBox.Thermal.Services;

/// <summary>
/// 旧 import_data / get_data 的本地 JSON 库。磁盘格式保持与旧项目一致（snake_case），
/// 旧 data.json 复制到新路径即可复用。
/// </summary>
public static class ThermalStore {
    private static readonly JsonSerializerOptions SerializerOptions = new() {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string GetDefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ModerBox", "Thermal", "data.json");

    public static ThermalStoreFile Load(string? path = null) {
        path ??= GetDefaultPath();
        if (!File.Exists(path)) return new ThermalStoreFile();
        var json = File.ReadAllText(path);
        if (string.IsNullOrWhiteSpace(json)) return new ThermalStoreFile();
        return JsonSerializer.Deserialize<ThermalStoreFile>(json, SerializerOptions) ?? new ThermalStoreFile();
    }

    public static void Save(ThermalStoreFile store, string? path = null) {
        ArgumentNullException.ThrowIfNull(store);
        path ??= GetDefaultPath();
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, JsonSerializer.Serialize(store, SerializerOptions));
    }

    public static ThermalDataset ImportData(string imagePath, IEnumerable<ThermalRecord> records, string? path = null) {
        if (string.IsNullOrWhiteSpace(imagePath)) throw new ArgumentException("图片目录不能为空", nameof(imagePath));
        var store = Load(path);
        var dataset = new ThermalDataset { ImagePath = imagePath, Records = records.Select(r => r.Clone()).ToList() };
        store.Datasets.Add(dataset);
        Save(store, path);
        return dataset;
    }
}
