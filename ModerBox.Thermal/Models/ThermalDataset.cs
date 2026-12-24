using System.Text.Json.Serialization;

namespace ModerBox.Thermal.Models;

/// <summary>旧 import_data 存进 data.json 的一条记录：一个图片目录 + 该目录对应的台账行。</summary>
public sealed class ThermalDataset {
    [JsonPropertyName("image_path")] public string ImagePath { get; set; } = string.Empty;
    [JsonPropertyName("excel_datas")] public List<ThermalRecord> Records { get; set; } = new();
}

/// <summary>data.json 的根对象（旧 JsonData）。</summary>
public sealed class ThermalStoreFile {
    [JsonPropertyName("datas")] public List<ThermalDataset> Datasets { get; set; } = new();
}
