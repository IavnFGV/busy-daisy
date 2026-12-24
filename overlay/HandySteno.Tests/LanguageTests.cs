using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using HandySteno.Client;
using Xunit;

namespace HandySteno.Tests;

[CollectionDefinition("Language", DisableParallelization = true)]
public class LanguageGroup;

[Collection("Language")]
public partial class LanguageTests
{
    [Theory]
    [InlineData("Я", "Me")]
    [InlineData("Собеседники", "Others")]
    [InlineData("Собеседник 2", "Speaker 2")]
    [InlineData("Собеседник ?", "Speaker ?")]
    [InlineData("Новый собеседник 1", "New speaker 1")]
    [InlineData("Собеседник 1, запись 3", "Speaker 1, recording 3")]
    [InlineData("Яна", "Яна")]
    [InlineData("Собеседник с выставки", "Собеседник с выставки")]
    public void NamesNobodyGaveFollowTheWindow(string kept, string shown)
    {
        Assert.Equal(kept, NameOnWire.Shown(kept));
        try
        {
            CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-US");
            Assert.Equal(shown, NameOnWire.Shown(kept));
        }
        finally { RussianTexts.Choose(); }
    }

    private static readonly string[] Projects = ["HandySteno.Client", "HandySteno.Motion", "HandySteno.Overlay"];

    // Russian words that are not phrases of the window: marks in the files of a call, titles of windows and names of states.
    private static readonly string[] Data = ["Ромашка", "Стенограф", "Русский", "кадр", "надпись", "скрыто"];

    [Fact]
    public void EveryPhraseIsInTheDictionaries()
    {
        var code = Projects.SelectMany(Files).ToArray();
        var states = Literal().Matches(code.Single(file => file.Name == "GardenModel.cs").Text).Select(match => match.Groups[1].Value).ToHashSet();
        var lonely = code.Where(file => !file.Name.Contains("Demo") && file.Name is not ("RaysGallery.cs" or "GardenModel.cs" or "NameOnWire.cs"))
            .SelectMany(file => Literal().Matches(file.Text).Select(match => match.Groups[1].Value)
                .Where(text => Russian().IsMatch(text) && !Data.Contains(text) && !states.Contains(text) && !states.Any(state => state.StartsWith(text) && text.EndsWith('.')))
                .Select(text => $"{file.Name}: {text}")).ToArray();
        Assert.Empty(lonely);
        Assert.Empty(code.Where(file => Pair().IsMatch(file.Text)).Select(file => file.Name));
    }

    [Fact]
    public void TheCodeAndTheDictionariesHaveTheSameKeys()
    {
        var known = Projects.ToDictionary(project => project, project => Phrases(project, "ru"));
        Assert.Equal(known.Sum(project => project.Value.Count), known.SelectMany(project => project.Value.Keys).Distinct().Count());
        foreach (var project in Projects)
        {
            var (russian, english, code) = (known[project], Phrases(project, "en"), Files(project));
            Assert.Equal(russian.Keys.Order(), english.Keys.Order());
            Assert.DoesNotContain(english.Values, text => Russian().IsMatch(text));
            var written = code.SelectMany(file => Literal().Matches(file.Text).Concat(InXaml().Matches(file.Text))).Select(match => match.Groups[1].Value).ToHashSet();
            Assert.Empty(russian.Keys.Where(key => !written.Contains(key) && !written.Contains(Form().Replace(key, ""))));

            var asked = code.SelectMany(file => Asked().Matches(file.Text).Concat(InXaml().Matches(file.Text))).ToArray();
            Assert.Empty(asked.Select(match => match.Groups[1].Value).Where(key => key != "" && !russian.ContainsKey(key)));
            // A phrase with {0} that gets no value would show the braces, and a value nobody shows is a mistake.
            Assert.Empty(asked.Where(match => match.Groups[1].Value != "" && russian[match.Groups[1].Value].Contains("{0}") != match.Value.EndsWith(',')).Select(match => match.Value));
            var many = code.SelectMany(file => Many().Matches(file.Text)).Select(match => match.Groups[1].Value);
            Assert.Empty(many.Where(key => !new[] { "one", "few", "many" }.All(form => russian.ContainsKey($"{key}.{form}"))));
        }
    }

    [Fact]
    public void ANameFollowsTheLanguageAfterItCame()
    {
        var speaker = System.Text.Json.JsonSerializer.Deserialize<Speaker>("""{"Id":2,"Name":"Собеседник 2","Count":1}""")!;
        Assert.Equal("Собеседник 2", speaker.Name);
        try
        {
            CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo("en-US");
            Assert.Equal("Speaker 2", speaker.Name);
        }
        finally { RussianTexts.Choose(); }
        Assert.Equal("Собеседник 2", speaker.Name);
    }

    [Theory]
    [InlineData("ru-RU", 1, "1 запись")]
    [InlineData("ru-RU", 3, "3 записи")]
    [InlineData("ru-RU", 11, "11 записей")]
    [InlineData("ru-RU", 21, "21 запись")]
    [InlineData("en-US", 1, "1 recording")]
    [InlineData("en-US", 21, "21 recordings")]
    public void ANumberChoosesTheForm(string language, int count, string text)
    {
        try
        {
            CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(language);
            Assert.Equal(text, Speech.Many("bulk.records", count));
        }
        finally { RussianTexts.Choose(); }
    }

    private static (string Name, string Text)[] Files(string project) =>
        [.. new[] { "*.cs", "*.xaml" }.SelectMany(kind => Directory.GetFiles(Path.Combine(Here(), "..", project), kind))
            .Select(file => (Path.GetFileName(file), Comment().Replace(File.ReadAllText(file), "")))];

    private static Dictionary<string, string> Phrases(string project, string language) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Here(), "..", project, "texts", $"{language}.json")))!;

    [GeneratedRegex("""(?m)<!--[\s\S]*?-->|^\s*//.*$|(?<=[;{}),])\s+//\s.*$""")] private static partial Regex Comment();
    [GeneratedRegex(@"(?<!\\)""((?:\\.|[^""\\\r\n])*)""")] private static partial Regex Literal();
    [GeneratedRegex("[А-Яа-яЁё]")] private static partial Regex Russian();
    [GeneratedRegex(@"\bSpeech\.Of\(|\{\w+:Say\b")] private static partial Regex Pair();
    [GeneratedRegex(@"\{garden:Text ([\w.-]+)\}")] private static partial Regex InXaml();
    [GeneratedRegex("""\bSpeech\.Text\("([\w.-]+)"[,)]""")] private static partial Regex Asked();
    [GeneratedRegex("""\bSpeech\.Many\("([\w.-]+)",""")] private static partial Regex Many();
    [GeneratedRegex(@"\.(one|few|many)$")] private static partial Regex Form();
    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
