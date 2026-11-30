using System.Text.Json;
using Xunit;

namespace UsageBar.Core.Tests;

/// Provider preferences still round-trip without reflection under NativeAOT.
public class JsonFilesTests
{
    static string Temp(string name) => Path.Combine(Path.GetTempPath(), "ub-json-" + Guid.NewGuid().ToString("N"), name);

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
}
