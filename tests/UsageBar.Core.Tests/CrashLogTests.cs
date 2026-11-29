using Xunit;

namespace UsageBar.Core.Tests;

public class CrashLogTests
{
    static string Temp() => Path.Combine(Path.GetTempPath(), "ub-crash-" + Guid.NewGuid().ToString("N"), "crash.log");
    static Exception Thrown(string message) { try { throw new InvalidOperationException(message); } catch (Exception e) { return e; } }

    [Fact] public void An_error_is_written_with_time_version_place_and_stack()
    {
        var file = Temp(); CrashLog.Reset();
        try
        {
            Assert.True(CrashLog.Write(file, "bar window, message 0x113", Thrown("boom"), "1.2.3", new DateTimeOffset(2026, 11, 14, 9, 30, 0, TimeSpan.FromHours(2))));
            var text = File.ReadAllText(file);
            Assert.Contains("[2026-11-14 09:30:00 +02:00] Usage Bar 1.2.3, bar window, message 0x113", text);
            Assert.Contains("System.InvalidOperationException: boom", text); Assert.Contains("CrashLogTests.Thrown", text);
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact] public void The_same_error_stops_being_written_after_a_few_times_but_a_different_one_still_is()
    {
        var file = Temp(); CrashLog.Reset();
        try
        {
            var written = 0;
            for (var i = 0; i < 40; i++) if (CrashLog.Write(file, "paint", Thrown("same"), "1", DateTimeOffset.Now)) written++;
            Assert.Equal(CrashLog.MaxRepeats, written);
            Assert.Contains("no longer written", File.ReadAllText(file));
            Assert.True(CrashLog.Write(file, "paint", Thrown("other"), "1", DateTimeOffset.Now));
            Assert.True(CrashLog.Write(file, "timer", Thrown("same"), "1", DateTimeOffset.Now));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact] public void A_long_log_is_cut_back_to_its_newer_part()
    {
        var file = Temp(); CrashLog.Reset();
        try
        {
            for (var i = 0; i < 400; i++) CrashLog.Write(file, "place " + i, Thrown(new string('x', 1000)), "1", DateTimeOffset.Now);
            var text = File.ReadAllText(file);
            Assert.True(text.Length < CrashLog.MaxBytes + 20_000, "length " + text.Length);
            Assert.StartsWith("[", text); Assert.Contains("place 399", text); Assert.DoesNotContain("place 0\r", text.Replace("place 0,", "place 0\r"));
        }
        finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
    }

    [Fact] public void A_log_that_cannot_be_written_never_throws()
    {
        CrashLog.Reset();
        Assert.False(CrashLog.Write(Path.Combine("Z:\\no<such>\\dir", "crash.log"), "x", Thrown("y"), "1", DateTimeOffset.Now));
    }
}
