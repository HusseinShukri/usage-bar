using System.Text.Json;
using Xunit;

namespace UsageBar.Core.Tests;

/// Provider preferences still round-trip without reflection under NativeAOT.
public class JsonFilesTests
{
    static string Temp(string name) => Path.Combine(Path.GetTempPath(), "ub-json-" + Guid.NewGuid().ToString("N"), name);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Missing_or_corrupt_settings_still_show_the_default_providers(bool corrupt)
    {
        var file = Temp("settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            if (corrupt) File.WriteAllText(file, "{broken");
            var settings = BarSettings.Load(file);
            Assert.Equal(new[] { "claude", "codex" }, settings.Providers.Where(p => p.Enabled).Select(p => p.Id));
            Assert.Equal(2, ProviderView.Select(ProviderView.Starting(), settings.Providers).Count);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact]
    public void Saving_settings_publishes_a_new_file_instead_of_overwriting_the_previous_one()
    {
        var file = Temp("settings.json");
        try
        {
            new BarSettings { SizePercent = 70 }.Normalize().Save(file);
            var original = File.ReadAllText(file);
            using var before = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            new BarSettings { SizePercent = 90 }.Normalize().Save(file);
            Assert.Equal(90, BarSettings.Load(file).SizePercent);
            using var reader = new StreamReader(before);
            Assert.Equal(original, reader.ReadToEnd());
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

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
