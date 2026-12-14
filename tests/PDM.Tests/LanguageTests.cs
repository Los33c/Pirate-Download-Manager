using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using PDM.Core;
using Xunit;

namespace PDM.Tests;

/// <summary>Every translation has every text, and placeholders match. Changes the language of the process, so nothing here may run beside the engine tests.</summary>
[Collection(nameof(LanguageTests)), CollectionDefinition(nameof(LanguageTests), DisableParallelization = true)]
public partial class LanguageTests : IDisposable
{
    private static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", ".."));

    [GeneratedRegex("""\bL\.[TF]\("((?:[^"\\]|\\.)+)["]""")] private static partial Regex Used();
    [GeneratedRegex(@"\{\d\}|\$1")] private static partial Regex Placeholder();

    public void Dispose() => L.Use("en");

    private static string[] Texts() =>
    [
        .. Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\"))
            .SelectMany(f => Used().Matches(File.ReadAllText(f))).Select(m => JsonSerializer.Deserialize<string>($"\"{m.Groups[1].Value}\"")!)
            .Concat(Categories.All.Select(c => c.Name)).Append(Categories.General).Distinct(),
    ];

    public static TheoryData<string> Codes() =>
        [.. Directory.EnumerateFiles(Path.Combine(Root(), "src", "PDM.Core", "lang"), "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!)];

    [Theory, MemberData(nameof(Codes))]
    public void Translation_is_complete(string code)
    {
        L.Use(code);
        Assert.Equal(code, L.Code);
        var file = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Root(), "src", "PDM.Core", "lang", code + ".json")))!;
        Assert.Equal([], Texts().Except(file.Keys));
        foreach (var (english, text) in file)
        {
            Assert.False(string.IsNullOrWhiteSpace(text), english);
            Assert.Equal(Placeholder().Matches(english).Select(m => m.Value).Order(), Placeholder().Matches(text).Select(m => m.Value).Order());
            Assert.Equal(english.Count(c => c == '&'), text.Count(c => c == '&'));
        }
    }

    [Theory]
    [InlineData("pt-AO", "pt"), InlineData("pt-BR", "pt-BR"), InlineData("zh-TW", "zh-Hant"), InlineData("zh-CN", "zh-Hans"), InlineData("nb-NO", "no")]
    [InlineData("es-MX", "es"), InlineData("en-GB", "en"), InlineData("cy-GB", "en")]
    public void Regional_variants_use_the_closest_language(string windows, string expected)
    {
        L.Use(windows);
        Assert.Equal(expected, L.Code);
    }

    [Fact]
    public void Right_to_left_and_choices()
    {
        L.Use("ar");
        Assert.True(L.IsRightToLeft);
        Assert.NotEqual("Cancel", L.T("Cancel"));
        L.Use("en");
        Assert.False(L.IsRightToLeft);
        Assert.Equal("Cancel", L.T("Cancel"));
        Assert.Equal(Codes().Count + 1, L.Languages().Length);
    }
}
