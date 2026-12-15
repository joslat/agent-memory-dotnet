using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Services;
using FluentAssertions;

namespace AgentMemory.Tests.Integration.Repositories;

public sealed class PeriodEvidenceTests
{
    private static readonly DateTimeOffset Start = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeWindow Year = new() { StartUtc = Start, EndUtc = Start.AddYears(1).AddTicks(-1) };
    private static Fact Row(string id, string subject, string relation, string target) => new()
    {
        FactId = id, Subject = subject, Predicate = relation, Object = target,
        CreatedAtUtc = Start.AddYears(1), Confidence = 1,
    };

    private static PeriodIdentityFact Filing(Fact fact, string name, IdentityFactRole role) =>
        new(fact, name, "PERSON", [name], role, false);

    [Fact]
    public void AnEventNeedsOneOwnerLocalIdentityAndOneConsistentDate()
    {
        var row = Row("opening", "Show", "venue", "West") with { OccurredOn = Start.AddDays(3) };
        var first = new PeriodIdentityFact(row, "one", "EVENT", ["Winter Show", "Show"], IdentityFactRole.Subject, false);
        var second = first with { EntityId = "two", Names = ["Spring Show", "Show"] };
        var later = first with { Fact = row with { OccurredOn = Start.AddMonths(1) } };
        var now = Start.AddYears(2);
        PeriodEvidence.Anchor("Winter Show", [first, second], now)!.StartUtc.Should().Be(Start.AddDays(3));
        PeriodEvidence.Anchor("Show", [first, second], now).Should().BeNull();
        PeriodEvidence.Anchor("Show", [first, later], now).Should().BeNull();
        PeriodEvidence.Anchor("Show", [first with { Pending = true }], now).Should().BeNull();
        PeriodEvidence.Anchor("Show", [first], Start).Should().BeNull();
        var lastMonth = first with { Fact = row with {
            OccurredOn = new DateTimeOffset(9999, 12, 1, 0, 0, 0, TimeSpan.Zero),
            OccurredOnPrecision = DatePrecision.Month } };
        PeriodEvidence.Anchor("Show", [lastMonth], DateTimeOffset.MaxValue.AddDays(-12)).Should().BeNull();
        var extreme = first with { Fact = row with { OccurredOn = DateTimeOffset.MaxValue } };
        PeriodEvidence.Anchor("Show", [extreme], now).Should().BeNull();
        PeriodEvidence.Anchor("Show", Enumerable.Repeat(first, PeriodEvidence.PageSize).ToArray(), now).Should().BeNull();
        PeriodEvidence.EventName("Will I speak at the Winter Show?").Should().BeNull();
    }

    [Fact]
    public void OnlyAnExplicitRoleWithContemporaneousEndsCanSupplyADetail()
    {
        var link = Row("link", "Ira", "tutor", "Mira") with { ValidUntil = Start.AddMonths(3) };
        var work = Row("work", "Mira", "teaches", "maths");
        var source = Filing(link, "Ira", IdentityFactRole.Subject);
        var target = Filing(link, "Mira", IdentityFactRole.Object);
        var detail = Filing(work, "Mira", IdentityFactRole.Subject);
        var tooLate = detail with { Fact = work with { ValidFrom = link.ValidUntil } };
        const string question = "What did Ira's tutor teach in 2022?";
        IReadOnlyList<Fact> Expand(params PeriodIdentityFact[] rows) =>
            PeriodEvidence.Expand(question, Year, [], rows, 8, 0, 0);
        Expand(source, target, detail).Should().Contain(work);
        Expand(target, detail).Should().BeEmpty();
        Expand(source, target, tooLate).Should().NotContain(tooLate.Fact);
        Expand(source, target with { Pending = true }, detail).Should().NotContain(work);
        Expand(source, target with { Role = IdentityFactRole.Subject }, detail).Should().NotContain(work);
        Expand(source, target, detail, target with { EntityId = "other" }).Should().NotContain(work);
    }

    [Fact]
    public void ASettledEdgeCanIdentifyTheOtherEndWithoutAnExtraRoleFact()
    {
        var target = Filing(Row("job", "Jules", "teaches", "maths"), "Jules", IdentityFactRole.Subject);
        var edge = new RecalledRelationship
        {
            SourceName = "Sam", TargetName = "Jules",
            Relationship = new Relationship
            {
                RelationshipId = "r", RelationshipType = "TUTOR", SourceEntityId = "Sam", TargetEntityId = "Jules",
                Confidence = 1, CreatedAtUtc = Start.AddYears(1), ValidUntil = Start.AddMonths(3)
            }
        };
        var alternate = edge with { TargetName = "Kim",
            Relationship = edge.Relationship with { RelationshipId = "other", TargetEntityId = "Kim" } };
        const string query = "What did Sam’s tutor teach in 2022?";
        var accepted = PeriodEvidence.Follow(query, Year, [], [target], [edge], 4, 3);
        accepted.Facts.Should().Contain(target.Fact);
        accepted.Links.Should().ContainSingle();
        PeriodEvidence.Follow(query, Year, [], [target], [edge, alternate], 4, 3).Facts.Should().BeEmpty();
        var later = target with { Fact = target.Fact with { ValidFrom = edge.Relationship.ValidUntil } };
        PeriodEvidence.Follow(query, Year, [], [later], [edge], 4, 3).Facts.Should().BeEmpty();
        var dated = Row("dated-role", "Sam", "tutor", "Jules") with { ValidFrom = Start.AddMonths(8) };
        var undatedEdge = edge with { Relationship = edge.Relationship with { ValidUntil = null } };
        var early = target with { Fact = target.Fact with { ValidUntil = Start.AddMonths(3) } };
        PeriodEvidence.Follow(query, Year, [], [early, Filing(dated, "Sam", IdentityFactRole.Subject),
            Filing(dated, "Jules", IdentityFactRole.Object)], [undatedEdge], 4, 3).Facts.Should().BeEmpty();
    }

    [Fact]
    public void ASharedRoleShowsBothAssertionsWithoutInferringOneHoldersDetails()
    {
        var a = Filing(Row("a", "user", "tutor", "Kay"), "Kay", IdentityFactRole.Object);
        var b = Filing(Row("b", "user", "tutor", "May"), "May", IdentityFactRole.Object);
        var detail = Filing(Row("c", "Kay", "teaches", "music"), "Kay", IdentityFactRole.Subject);
        var facts = PeriodEvidence.Expand("Who was my tutor in 2022?", Year, [], [a, b, detail], 8, 0, 0);
        facts.Select(f => f.FactId).Should().BeEquivalentTo("a", "b");
    }

    [Fact]
    public void ADetailCannotBridgeDisjointIntervalsOrUseAnUnrelatedRole()
    {
        var link = Row("link", "user", "friend", "Rita") with { ValidUntil = Start.AddMonths(3) };
        var role = Filing(link, "Rita", IdentityFactRole.Object);
        var work = Filing(Row("job", "Rita", "role", "pilot"), "Rita", IdentityFactRole.Subject);
        var result = PeriodEvidence.Expand("Did my tutor meet a friend in 2022?", Year, [], [role, work], 8, 0, 0);
        result.Should().BeEmpty();
    }
}
