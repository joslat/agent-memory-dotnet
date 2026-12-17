using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Core.Extraction;
using FluentAssertions;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

public sealed class FamilyIntroductionTests
{
    [Theory]
    [InlineData("explicit", true)]
    [InlineData("role-first", true)]
    [InlineData("role-last", true)]
    [InlineData("possessive", true)]
    [InlineData("separate", false)]
    [InlineData("denial", false)]
    [InlineData("actor-switch", false)]
    [InlineData("second-relative", false)]
    [InlineData("same-name", false)]
    [InlineData("overlap", false)]
    [InlineData("non-family", false)]
    [InlineData("company", false)]
    [InlineData("actor-institution", false)]
    [InlineData("uncertain-action", false)]
    [InlineData("partial", false)]
    [InlineData("unquoted", false)]
    [InlineData("assistant", false)]
    [InlineData("wrong-turn", false)]
    [InlineData("temporal", false)]
    [InlineData("replaced", false)]
    [InlineData("weak", false)]
    [InlineData("both", false)]
    [InlineData("unrelated", false)]
    [InlineData("new-alias", false)]
    [InlineData("extra-fact", false)]
    public void Only_one_grounded_family_introduction_can_supply_missing_people(string mode, bool eligible)
    {
        new IdentityResolutionOptions().ObserveQuotedFamilyIntroductions.Should().BeFalse();
        string source = mode switch
        {
            "company" => "Valley Clinic", "same-name" => "Teri Dean", "overlap" => "Teri Dean West", _ => "Gil Moon"
        };
        string actor = mode == "actor-institution" ? "West Academy" : "Teri Dean";
        string role = mode == "non-family" ? "doctor" : "aunt";
        string verb = mode == "uncertain-action" ? "perhaps" : "repairs";
        string value = mode == "uncertain-action" ? "repairs lamps" : "lamps";
        string text = mode switch
        {
            "role-first" => $"As the {role} of {source}, {actor} repairs lamps.",
            "role-last" => $"{actor} (the {role} of {source}) repairs lamps.",
            "explicit" => $"{actor} is the {role} of {source} and repairs lamps.",
            "separate" => $"{actor} is the {role} of {source}. {actor} repairs lamps.",
            "denial" => $"{actor} (not {source}'s {role}) repairs lamps.",
            "actor-switch" => $"{source}'s {role} {actor} says Cam Lake repairs lamps.",
            "second-relative" => $"{source}'s other {role} {actor} repairs lamps.",
            _ => $"{source}'s {role} {actor} {verb} {value}."
        };
        var relation = new ExtractedFact
        {
            Subject = source, Predicate = role, Object = actor,
            SourceQuoteStart = mode == "partial" ? 1 : 0, SourceQuoteEnd = text.Length,
            SourceRole = mode == "assistant" ? "assistant" : "user"
        };
        var action = new ExtractedFact
        {
            Subject = actor, Predicate = verb, Object = value,
            SourceQuoteStart = 0, SourceQuoteEnd = mode == "unquoted" ? null : text.Length,
            SourceTurn = mode == "wrong-turn" ? 2 : null,
            OccurredOn = mode == "temporal" ? DateTimeOffset.UnixEpoch : null,
            ReplacesId = mode == "replaced" ? "prior" : null, Confidence = mode == "weak" ? .2 : .9
        };
        var supplied = new ExtractedEntity { Name = actor, Type = "PERSON" };
        ExtractedEntity[] mentions = mode switch
        {
            "both" => [supplied, supplied with { Name = source }],
            "unrelated" => [supplied with { Name = "Cam Lake" }],
            "new-alias" => [supplied with { Aliases = [source] }],
            "role-first" => [supplied],
            _ => []
        };
        ExtractedFact[] facts = mode == "extra-fact" ? [action, relation, action] : [action, relation];
        var result = FamilyIntroduction.Find(text, facts, mentions, .5);
        (result is not null).Should().Be(eligible);
        if (eligible) (result!.Role, result.Action).Should().Be((relation, action));
    }
}
