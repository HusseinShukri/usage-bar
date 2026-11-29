using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace UsageBar.Core.Tests;

/// The three files are written without reflection (so the app can be native code). What is written must be exactly what the
/// reflection serializer wrote before, and files from before must still load.
public class JsonFilesTests
{
    static string Temp(string name) => Path.Combine(Path.GetTempPath(), "ub-json-" + Guid.NewGuid().ToString("N"), name);
    static readonly DateTimeOffset T = new(2026, 11, 14, 9, 30, 0, TimeSpan.FromHours(2));

    [Fact] public void Settings_are_written_as_before_and_load_back()
    {
        var file = Temp("settings.json");
        try
        {
            var s = new BarSettings { SizePercent = 70, Side = Side.Top, TextPlace = TextPlace.Left, ColorBlindSafe = true }.Normalize();
            s.Providers[0].Colors["weekly:fable"] = "#FFC94D"; s.Providers[0].Hidden.Add("session"); s.Providers[0].Order.Add("weekly");
            s.Save(file);
            Assert.Equal(JsonSerializer.Serialize(s, new JsonSerializerOptions { WriteIndented = true }), File.ReadAllText(file));
            var back = BarSettings.Load(file);
            Assert.Equal(JsonSerializer.Serialize(s), JsonSerializer.Serialize(back));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact] public void The_cache_is_written_as_before_and_load_back()
    {
        var file = Temp("cache.json");
        try
        {
            IReadOnlyList<ProviderUsage> usage =
            [
                new("claude", "Claude", [new UsageWindow("5h", 27, T.AddHours(2), false, "session"), new UsageWindow("Fable", 31.5, null, true, "weekly:fable", "detail")], ProviderStatus.Ok, T),
                new("codex", "Codex", [], ProviderStatus.TokenExpired, null, "Token expired", TimeSpan.FromMinutes(4)),
            ];
            UsageCache.Save(file, usage);
            var old = new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
            Assert.Equal(JsonSerializer.Serialize(usage, old), File.ReadAllText(file));
            var back = UsageCache.Load(file);
            Assert.Equal(JsonSerializer.Serialize(usage, old), JsonSerializer.Serialize(back, old));
            Assert.Equal(ProviderStatus.TokenExpired, back[1].Status); Assert.Equal("weekly:fable", back[0].Windows[1].Key);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact] public void The_history_is_written_as_before_and_load_back()
    {
        var file = Temp("history.json");
        try
        {
            var data = new Dictionary<string, List<Sample>> { ["claude/session"] = [new Sample(T, 10), new Sample(T.AddMinutes(20), 14.5)] };
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(data));   // a file from before
            var h = UsageHistory.Load(file);
            var again = Temp("history.json"); h.Save(again);
            try { Assert.Equal(File.ReadAllText(file), File.ReadAllText(again)); }
            finally { Directory.Delete(Path.GetDirectoryName(again)!, true); }
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }
}
