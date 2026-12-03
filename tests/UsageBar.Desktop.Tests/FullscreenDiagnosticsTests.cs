using System.Reflection;
using UsageBar.Desktop;
using Xunit;

namespace UsageBar.Desktop.Tests;

public sealed class FullscreenDiagnosticsTests
{
    [Fact]
    public void The_diagnostic_entry_point_is_public_and_returns_a_cli_exit_code()
    {
        Assert.True(typeof(FullscreenProbe).IsPublic);
        var method = typeof(FullscreenProbe).GetMethod(nameof(FullscreenProbe.RunDiagnostics),
            BindingFlags.Public | BindingFlags.Static, [typeof(string[]), typeof(TextWriter), typeof(TextWriter)]);
        Assert.NotNull(method);
        Assert.Equal(typeof(int), method.ReturnType);
    }

    [Theory]
    [InlineData("--other")]
    [InlineData("0,0,10,-1")]
    [InlineData("2147483640,0,10,10")]
    [InlineData("-2147483648,0,2147483647,10")]
    [InlineData("synthetic-private-argument\nnever-echo")]
    public void Bad_arguments_fail_closed_before_native_discovery_and_do_not_echo_the_input(string argument)
    {
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(2, FullscreenProbe.RunDiagnostics([argument], output, error));
        Assert.Equal("", output.ToString());
        Assert.Equal("Usage: UsageBar --fullscreen-probe [x,y,width,height] [--seconds 1..60]" + Environment.NewLine, error.ToString());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("61")]
    [InlineData("-1")]
    [InlineData("x")]
    public void Sampling_is_bounded_and_validated_before_the_native_call(string duration)
    {
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(2, FullscreenProbe.RunDiagnostics(["--seconds", duration], output, error));
        Assert.Equal("", output.ToString());
        Assert.Contains("--seconds 1..60", error.ToString());
    }

    [Fact]
    public void Extra_or_incomplete_arguments_never_fall_through_to_start_the_app()
    {
        string[][] inputs = [["--seconds"], ["0,0,10,10", "extra"], ["--seconds", "1", "extra"], ["0,0,10,10", "--seconds"]];
        foreach (var args in inputs)
        {
            var output = new StringWriter(); var error = new StringWriter();
            Assert.Equal(2, FullscreenProbe.RunDiagnostics(args, output, error));
            Assert.Equal("", output.ToString());
        }
    }

    [Fact]
    public void A_valid_windows_diagnostic_is_explicitly_unsupported_and_never_loads_a_native_backend()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Never probe user windows from unit tests");
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(0, FullscreenProbe.RunDiagnostics(["0,0,1920,1080", "--seconds", "1"], output, error));
        Assert.Equal("", error.ToString());
        var lines = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("fullscreen probe on unsupported platform (Windows)", lines[0]);
        Assert.EndsWith(" show NotProbed", lines[1]);
    }
}
