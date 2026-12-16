using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ModerBox.Comtrade.FilterWaveform {
    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
    [JsonSerializable(typeof(List<ACFilter>))]
    internal partial class ACFilterDataJsonContext : JsonSerializerContext {
    }
}
