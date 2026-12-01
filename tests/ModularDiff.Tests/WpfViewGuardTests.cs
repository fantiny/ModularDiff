using System.Text.RegularExpressions;

/// <summary>
/// Guards on the WPF sources that a unit test cannot read any other way: colours and theme data
/// that the view layer owns. (The logic that used to be tested here through reflection over the
/// built GUI — the folder tree, its view model, the language engine — moved into the
/// presentation layer and is tested directly: PresentationTests.)
/// </summary>
internal static class WpfViewGuardTests
{
    public static async Task Run(Func<string, Func<Task>, Task> test)
    {
        string sourceDirectory = Path.Combine(DesktopGuardTests.RepoRoot(), "windows", "ModularDiff.Gui");

        await test("WPF Theme: the built-in fallbacks are the theme files, colour for colour", () =>
        {
            // The fallback is what a window shows when a theme file is missing — then nothing should look different.
            // Read from the source: the Theme class cannot be instantiated off Windows (its static constructor needs WPF brushes).
            string source = File.ReadAllText(Path.Combine(sourceDirectory, "Controls", "Theme.cs"));
            foreach (var (name, method) in new[] { ("light", "BuiltInLight"), ("dark", "BuiltInDark") })
            {
                int start = source.IndexOf($"Dictionary<string, string> {method}()", StringComparison.Ordinal);
                Check(start >= 0, $"Theme.cs has no {method} any more — this test reads it");
                string body = source[start..source.IndexOf("};", start, StringComparison.Ordinal)];
                var builtIn = Regex.Matches(body, @"\[""([A-Za-z]+)""\]\s*=\s*""(#[0-9A-Fa-f]{6})""").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.Ordinal);
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(sourceDirectory, "themes", $"theme-{name}.json")));
                var colors = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var property in doc.RootElement.GetProperty("colors").EnumerateObject()) colors[property.Name] = property.Value.GetString() ?? "";
                string[] differs = colors.Keys.Union(builtIn.Keys).Where(key => !string.Equals(colors.GetValueOrDefault(key), builtIn.GetValueOrDefault(key), StringComparison.OrdinalIgnoreCase)).ToArray();
                Check(differs.Length == 0, $"theme-{name}.json and {method} disagree on: {string.Join(", ", differs.Select(key => $"{key} ({colors.GetValueOrDefault(key)} vs {builtIn.GetValueOrDefault(key)})"))}");
            }
            return Task.CompletedTask;
        });

        await test("WPF DiffPane: syntax colours come from the theme, never from a literal", () =>
        {
            // The built-in regex highlighter painted comments, strings and keywords in three hard-coded light colours — in the dark theme too.
            string source = File.ReadAllText(Path.Combine(sourceDirectory, "Controls", "DiffPane.cs"));
            Check(!Regex.IsMatch(source, @"SetForegroundBrush\((?s)[^;]*Brush\(""#"), "DiffPane paints a token in a hard-coded colour; take it from Theme instead");
            return Task.CompletedTask;
        });
    }

    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
