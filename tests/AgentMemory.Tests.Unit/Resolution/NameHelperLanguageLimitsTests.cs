using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Core.Resolution;
using FluentAssertions;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// LANGUAGE-LIMITS (strategy architecture review 11, section 2.4 rows 1 and 2; step 1 (b)): what the evidence-selection
/// preset's name helpers do with lines that are not English. They find a name by its capital letter, and the line judge
/// drops English question words only. These tests state the limits as they are, so a fix shows as a changed test:
/// <list type="bullet">
/// <item>a script without letter case (Chinese, Japanese, Korean, Thai, Arabic, Hebrew, Devanagari) has no name to the
/// helpers: the relation anchor finds no relation line (and asks nothing), the referent lane is asked but adds nothing,
/// the namesake line judge sees no name word in the question (and asks nothing);</item>
/// <item>German capitalises every noun: a common noun is taken for a name, so more lines are relation lines, a referent
/// can be "Firma Siemens" with the form "firma", and a German question word that opens the question is a name word.</item>
/// </list>
/// </summary>
public sealed class NameHelperLanguageLimitsTests
{
    private static readonly ReferentLane.Owner Owner = new();

    private static Fact T(string subject, string predicate, string @object) => new()
    {
        FactId = "x", Subject = subject, Predicate = predicate, Object = @object, Confidence = 0.9,
        CreatedAtUtc = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
    };

    private static string Forms(Fact line) =>
        string.Join("|", ReferentLane.Forms(ReferentLane.Names(line, Owner), Owner, new Dictionary<string, IReadOnlyList<string>>()).Select(f => f.Form));

    [Theory]
    [InlineData("user", "has sister", "王芳")]
    [InlineData("user", "姐姐是", "王芳")]
    [InlineData("佐藤", "works with", "鈴木")]
    [InlineData("user", "의 언니는", "김민지")]
    [InlineData("user", "has sister", "สมศรี")]
    [InlineData("user", "has sister", "فاطمة")]
    [InlineData("user", "has sister", "שרה כהן")]
    [InlineData("user", "has sister", "प्रिया शर्मा")]
    public void Limit_a_caseless_script_has_no_name_so_no_relation_line_and_no_referent_form(string subject, string predicate, string @object)
    {
        var line = T(subject, predicate, @object);

        RelationAnchor.IsRelation(line, Owner).Should().BeFalse();
        RelationAnchor.Caps(@object, Owner).Should().BeEmpty();
        Forms(line).Should().BeEmpty();
    }

    [Theory]
    [InlineData("王芳在哪里工作？", "王芳")]
    [InlineData("佐藤さんはどこで働いていますか？", "佐藤")]
    [InlineData("김민지는 어디에서 일해요?", "김민지")]
    public void Limit_a_caseless_question_has_no_name_word_even_when_it_says_a_recalled_name_whole(string question, string recalled)
    {
        NamesakeLineJudge.NameWords(question, [recalled]).Should().BeEmpty();
    }

    [Fact]
    public void Limit_german_common_nouns_are_taken_for_names()
    {
        var line = T("user", "arbeitet bei", "der Firma Siemens");

        RelationAnchor.IsRelation(line, Owner).Should().BeTrue();
        Forms(line).Should().Be("firma siemens|firma");
        RelationAnchor.IsRelation(T("user", "wohnt in", "einer Wohnung"), Owner).Should().BeTrue();
        RelationAnchor.IsRelation(T("user", "lives in", "a flat"), Owner).Should().BeFalse("the English control: no name, no relation line");
    }

    [Fact]
    public void Limit_german_question_and_common_words_are_name_words()
    {
        NamesakeLineJudge.NameWords("Wann hat meine Schwester Geburtstag?", []).Should().BeEquivalentTo("wann", "schwester", "geburtstag");
        NamesakeLineJudge.NameWords("When is my sister's birthday?", []).Should().BeEmpty("the English control: question words are dropped");
    }

    [Fact]
    public void Names_in_a_cased_script_other_than_latin_are_found()
    {
        Forms(T("user", "has sister", "Марта Руис")).Should().Be("марта руис|марта");
        Forms(T("user", "has sister", "Μαρία Παππά")).Should().Be("μαρια παππα|μαρια");
    }
}
