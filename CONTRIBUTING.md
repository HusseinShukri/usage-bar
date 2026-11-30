# Contributing to Usage Bar

You don't need to write C# to help. If the bar shows the wrong limit, tell us which provider and which limit you were looking at. If it lands on the wrong monitor, tell us where the monitors sit and what display scaling each uses.

- [Report a bug or suggest a feature](https://github.com/HusseinShukri/usage-bar/issues/new/choose). Check [existing issues](https://github.com/HusseinShukri/usage-bar/issues) first so the details stay in one place.
- For an accessibility barrier, see [Accessibility](ACCESSIBILITY.md). A written description is enough; screenshots are optional.
- If credentials or someone else's data could be exposed, follow the [security policy](SECURITY.md) instead of opening an issue.

## Making a change

1. Fork the repository and make a branch for your change. For a new provider or a large change to how the bar works, open an issue first to discuss what it should do.
2. On Windows with the .NET 10 SDK, run the tests from the repository root. They don't need a Claude or Codex login:

   ```powershell
   dotnet test UsageBar.slnx -c Release
   ```

   The usage parsing and layout logic are in `src/UsageBar.Core`; their tests are in `tests/UsageBar.Core.Tests`. If you change a feed, run its [Claude capture](tests/ClaudeCapture/VERIFY.md) or [Codex process](tests/CodexTransport/README.md) checks on Windows too. For a native build, see [Build it yourself](README.md#get-it). The build script installs a local copy; you don't need to run it just to run the tests.
3. Open a pull request against `main`. Describe what changes for the person using the bar and what you tested. For a visual change, use demo data for any pictures you share. Don't include CLI login files, tokens, or unredacted logs.

Please follow the [code of conduct](CODE_OF_CONDUCT.md) in issues and pull requests.
