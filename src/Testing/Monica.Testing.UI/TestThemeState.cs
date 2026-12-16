using Microsoft.Extensions.Options;
using Monica.Modules;
using Monica.UI.Shell.State;

namespace Monica.Testing.UI;

/// <summary>
/// A deterministic light Console theme for tests. State transitions use the production contract
/// without browser storage, JavaScript or a document host.
/// </summary>
public sealed class TestThemeState() : ThemeState(Options.Create(new ModuleUIConsoleOption()));
