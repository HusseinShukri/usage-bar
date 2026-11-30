using System.Text.Json.Serialization;

namespace UsageBar.Core;

// Settings remain byte-compatible with the released app.
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(BarSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
