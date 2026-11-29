using System.Text.Json.Serialization;

namespace UsageBar.Core;

// Source-generated JSON for the three files the app keeps. No reflection, so the app can be compiled to native code and trimmed.
// The output must stay byte for byte what the reflection serializer wrote (see JsonFilesTests): people already have these files.

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(List<ProviderUsage>))]
[JsonSerializable(typeof(IReadOnlyList<ProviderUsage>))]
internal sealed partial class CacheJson : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(BarSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;

[JsonSerializable(typeof(Dictionary<string, List<Sample>>))]
internal sealed partial class HistoryJson : JsonSerializerContext;
