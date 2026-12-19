using LANCommander.GOG.Inno;
using LANCommander.GOG.Manifest;

namespace LANCommander.GOG.Tests;

public class InnoExpressionTests
{
    [Theory]
    [InlineData("", "en", true)]
    [InlineData("en", "en", true)]
    [InlineData("EN", "en", true)]
    [InlineData("ru", "en", false)]
    [InlineData("en de", "de", true)]          // a plain list is alternatives
    [InlineData("en, de", "fr", false)]
    [InlineData("en or de", "de", true)]
    [InlineData("not ru", "en", true)]
    [InlineData("not ru", "ru", false)]
    [InlineData("(en or de) and not fr", "de", true)]
    [InlineData("(en or de) and not fr", "fr", false)]
    [InlineData("en and de", "en", false)]
    [InlineData("not (en or de)", "pl", true)]
    [InlineData("not not en", "en", true)]
    public void Evaluates_like_inno_setup(string expression, string language, bool expected) =>
        Assert.Equal(expected, InnoExpression.Matches(expression, language));

    [Theory]
    [InlineData("(en or de")]
    [InlineData("en and")]
    [InlineData("or")]
    [InlineData(")")]
    public void Keeps_the_file_when_the_condition_does_not_parse(string expression) =>
        Assert.True(InnoExpression.Matches(expression, "ru"));
}

public class InstallerLanguagesTests
{
    private static LanguageEntry Language(string name, string display) => new(name, display, 0, false, []);

    // As GOG's multi-language installers list them
    private static readonly LanguageEntry[] Modern =
    [
        Language("en-US", "English"),
        Language("de-DE", "Deutsch"),
        Language("pt-BR", "Português (Brasil)"),
        Language("cs-CZ", "Čeština"),
        Language("ru-RU", "Русский"),
    ];

    // Older installers name languages instead
    private static readonly LanguageEntry[] Named =
    [
        Language("english", "English"),
        Language("french", "Français"),
        Language("russian", "Русский"),
    ];

    [Theory]
    [InlineData("en", "en-US")]
    [InlineData("de", "de-DE")]
    [InlineData("br", "pt-BR")]       // GOG's code for Brazilian Portuguese
    [InlineData("cz", "cs-CZ")]       // GOG's code for Czech
    [InlineData("German", "de-DE")]
    [InlineData("ru-RU", "ru-RU")]
    [InlineData("fr", "en-US")]       // not offered: English
    [InlineData(null, "en-US")]
    public void Chooses_from_language_ids(string? wanted, string expected) =>
        Assert.Equal(expected, InstallerLanguages.Choose(Modern, wanted)?.Name);

    [Theory]
    [InlineData("en", "english")]
    [InlineData("fr", "french")]
    [InlineData("ru", "russian")]
    [InlineData("français", "french")]
    [InlineData("de", "english")]
    public void Chooses_from_language_names(string wanted, string expected) =>
        Assert.Equal(expected, InstallerLanguages.Choose(Named, wanted)?.Name);

    [Fact]
    public void Nothing_to_choose_with_one_language() =>
        Assert.Null(InstallerLanguages.Choose([Language("english", "English")], "de"));

    [Fact]
    public void Nothing_chosen_without_the_wanted_language_or_english() =>
        Assert.Null(InstallerLanguages.Choose([Language("german", "Deutsch"), Language("russian", "Русский")], "fr"));

    [Fact]
    public void Match_does_not_fall_back_to_english()
    {
        Assert.Null(InstallerLanguages.Match(Modern, "fr"));
        Assert.Equal("de-DE", InstallerLanguages.Match(Modern, "de")?.Name);
    }

    [Fact]
    public void Keeps_the_chosen_languages_files_and_the_shared_ones()
    {
        var english = Modern[0];

        Assert.True(InstallerLanguages.Applies("", english));
        Assert.True(InstallerLanguages.Applies("en-US", english));
        Assert.True(InstallerLanguages.Applies("en-US de-DE", english));
        Assert.False(InstallerLanguages.Applies("ru-RU", english));
        Assert.True(InstallerLanguages.Applies("ru-RU", null));
    }

    [Fact]
    public void Describes_a_language_for_the_report()
    {
        Assert.Equal("Deutsch (de-DE)", InstallerLanguages.Describe(Modern[1]));
        Assert.Equal("english", InstallerLanguages.Describe(Language("english", "english")));
    }
}
