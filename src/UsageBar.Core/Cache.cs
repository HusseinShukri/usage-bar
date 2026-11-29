using System.Text.Json;

namespace UsageBar.Core;

/// The last good numbers on disk, so the bar shows something the moment it starts.
public static class UsageCache
{
    public static void Save(string path, IReadOnlyList<ProviderUsage> usage)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(usage, CacheJson.Default.IReadOnlyListProviderUsage));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static IReadOnlyList<ProviderUsage> Load(string path)
    {
        try { return JsonSerializer.Deserialize(File.ReadAllText(path), CacheJson.Default.ListProviderUsage) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }
}
