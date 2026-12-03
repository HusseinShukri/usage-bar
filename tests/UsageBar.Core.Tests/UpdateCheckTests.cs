using Xunit;

namespace UsageBar.Core.Tests;

public class UpdateCheckTests
{
    [Theory]
    [InlineData("""{"tag_name":"v0.3.0","draft":false,"prerelease":false}""", "0.2.1", "0.3.0")]
    [InlineData("""{"tag_name":"v0.2.2"}""", "0.2.1+abc123", "0.2.2")]              // the app's own version may carry a commit id
    [InlineData("""{"tag_name":"0.10.0"}""", "0.9.9", "0.10.0")]                     // numbers, not text: 10 is after 9
    [InlineData("""{"tag_name":"v0.2.1"}""", "0.2.1", null)]                         // the same
    [InlineData("""{"tag_name":"v0.2.0"}""", "0.2.1", null)]                         // older
    [InlineData("""{"tag_name":"v0.3.0","draft":true}""", "0.2.1", null)]
    [InlineData("""{"tag_name":"v0.3.0","prerelease":true}""", "0.2.1", null)]
    [InlineData("""{"tag_name":"v0.3.0-rc.1","prerelease":false}""", "0.2.2", null)]
    [InlineData("""{"tag_name":"v0.3.0-beta+abc123"}""", "0.2.2", null)]
    [InlineData("""{"tag_name":"v0.3.0+abc123"}""", "0.2.2", "0.3.0")]
    [InlineData("""{"tag_name":"nightly"}""", "0.2.1", null)]
    [InlineData("""{"message":"Not Found"}""", "0.2.1", null)]                       // a private or missing project
    [InlineData("""[1,2]""", "0.2.1", null)]
    [InlineData("not json", "0.2.1", null)]
    [InlineData("", "0.2.1", null)]
    [InlineData(null, "0.2.1", null)]
    [InlineData("""{"tag_name":"v0.3.0"}""", "dev", null)]                           // an unknown own version offers nothing
    public void Only_a_newer_full_release_is_offered(string? json, string current, string? expected) => Assert.Equal(expected, UpdateCheck.Newer(json, current));

    private sealed class Fake(int status, string? body) : IUsageHttp
    {
        public string? Url; public IReadOnlyDictionary<string, string>? Headers;
        public Task<HttpResult> GetAsync(string url, IReadOnlyDictionary<string, string> headers, CancellationToken ct) { Url = url; Headers = headers; return Task.FromResult(new HttpResult(status, body)); }
    }

    [Fact] public async Task It_asks_GitHub_for_the_version_and_sends_nothing_about_the_user()
    {
        var http = new Fake(200, """{"tag_name":"v9.0.0"}""");
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal("9.0.0", await UpdateCheck.CheckAsync(http, "0.2.1", ct));
        Assert.Equal(UpdateCheck.LatestUrl, http.Url);
        Assert.Equal(["Accept", "User-Agent"], http.Headers!.Keys.Order());              // no Authorization, no cookie, nothing else
        Assert.Equal("UsageBar/0.2.1", http.Headers["User-Agent"]);
        Assert.Null(await UpdateCheck.CheckAsync(new Fake(404, null), "0.2.1", ct));
        Assert.Null(await UpdateCheck.CheckAsync(new Fake(403, """{"tag_name":"v9.0.0"}"""), "0.2.1", ct));   // rate limited: its body is not trusted
        Assert.Null(await UpdateCheck.CheckAsync(new Fake(0, null), "0.2.1", ct));           // offline
    }

    [Fact] public void The_offer_is_a_pill_in_the_title_row_only_when_there_is_one()
    {
        foreach (var tab in new[] { 0, 1 })
        {
            Assert.DoesNotContain(PanelLayout.Build(tab: tab).Controls, c => c.Id == "update");
            var controls = PanelLayout.Build(tab: tab, update: "0.3.0").Controls;
            var pill = Assert.Single(controls, c => c.Id == "update"); Assert.Equal("Get 0.3.0", pill.Label);
            var title = controls.First(c => c.Id == "title"); var exit = controls.First(c => c.Id == "exit");
            Assert.True(pill.Bounds.X >= PanelLayout.Pad && pill.Bounds.Right < exit.Bounds.X && pill.Bounds.Right < PanelLayout.Width / 2 - 40);   // left of the centred title
            Assert.True(pill.Bounds.Y >= title.Bounds.Y - 2 && pill.Bounds.Bottom <= controls.First(c => c.Id == "preview").Bounds.Y);
        }
    }
}
