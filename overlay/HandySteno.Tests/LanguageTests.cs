using System.Globalization;
using System.Runtime.CompilerServices;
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

    /// <summary>A new text in one language only is the usual mistake. States of heroes and the demo are not texts for people.</summary>
    [Fact]
    public void EveryTextOfTheWindowHasBothLanguages()
    {
        var folder = Path.Combine(Here(), "..", "HandySteno.Overlay");
        var lonely = Directory.GetFiles(folder, "*.xaml").SelectMany(file => Attribute().Matches(Comment().Replace(File.ReadAllText(file), ""))
            .Select(match => $"{Path.GetFileName(file)}: {match.Value}")).Where(text => !text.EndsWith("\"Русский\"")).ToArray();
        Assert.Empty(lonely);
    }

    [GeneratedRegex("""="(?!\{garden:Say )[^"]*[А-Яа-яЁё][^"]*"|="\{garden:Say [^"]*'[^']*[А-Яа-яЁё][^']*'\}""" + "\"")] private static partial Regex Attribute();
    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)] private static partial Regex Comment();
    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
