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

    private static IReadOnlyList<Fact> ExpandFacts(
        string question, TimeWindow period, IReadOnlyList<Fact> seeds, IReadOnlyList<PeriodIdentityFact> rows,
        int peopleLimit, int eventLimit, int identityLimit) =>
        PeriodEvidence.Resolve(question, period, seeds, rows, peopleLimit, eventLimit, identityLimit, [], 0, 0, rows).Facts;

    private static (IReadOnlyList<Fact> Facts, IReadOnlyList<RecalledRelationship> Links) Follow(
        string question, TimeWindow period, IReadOnlyList<Fact> facts, IReadOnlyList<PeriodIdentityFact> rows,
        IReadOnlyList<RecalledRelationship> edges, int detailLimit, int linkLimit,
        IReadOnlyList<PeriodIdentityFact>? history = null) =>
        PeriodEvidence.Resolve(question, period, facts, rows, 0, 0, 0, edges, detailLimit, linkLimit, history ?? rows);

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
            ExpandFacts(question, Year, [], rows, 8, 0, 0);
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
        var accepted = Follow(query, Year, [], [target], [edge], 4, 3);
        accepted.Facts.Should().Contain(target.Fact);
        accepted.Links.Should().ContainSingle();
        Follow(query, Year, [], [target], [edge, alternate], 4, 3).Facts.Should().BeEmpty();
        var later = target with { Fact = target.Fact with { ValidFrom = edge.Relationship.ValidUntil } };
        Follow(query, Year, [], [later], [edge], 4, 3).Facts.Should().BeEmpty();
        var dated = Row("dated-role", "Sam", "tutor", "Jules") with { ValidFrom = Start.AddMonths(8) };
        var undatedEdge = edge with { Relationship = edge.Relationship with { ValidUntil = null } };
        var early = target with { Fact = target.Fact with { ValidUntil = Start.AddMonths(3) } };
        Follow(query, Year, [], [early, Filing(dated, "Sam", IdentityFactRole.Subject),
            Filing(dated, "Jules", IdentityFactRole.Object)], [undatedEdge], 4, 3).Facts.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void RoleAmbiguitySurvivesASeedOrASingleObservedEdge(bool seed, bool reverse)
    {
        var a = Row("a", "Sam", "tutor", "Jules");
        var b = Row("b", "Sam", "tutor", "Kim");
        var job = Row("job", "Jules", "teaches", "maths");
        PeriodIdentityFact[] rows =
        [
            Filing(a, "Sam", IdentityFactRole.Subject), Filing(a, "Jules", IdentityFactRole.Object),
            Filing(b, "Sam", IdentityFactRole.Subject), Filing(b, "Kim", IdentityFactRole.Object),
            Filing(job, "Jules", IdentityFactRole.Subject),
        ];
        if (reverse) Array.Reverse(rows);
        var edge = new RecalledRelationship
        {
            SourceName = "Sam", TargetName = "Jules",
            Relationship = new Relationship
            {
                RelationshipId = "r", RelationshipType = "TUTOR", SourceEntityId = "Sam", TargetEntityId = "Jules",
                Confidence = 1, CreatedAtUtc = Start.AddYears(1)
            }
        };
        const string query = "What did Sam's tutor teach in 2022?";
        var expanded = ExpandFacts(query, Year, seed ? [a] : [], rows, 8, 0, seed ? 8 : 0);
        expanded.Select(f => f.FactId).Should().BeEquivalentTo("a", "b");
        var followed = Follow(query, Year, expanded, rows, [edge], 4, 3);
        followed.Facts.Select(f => f.FactId).Should().BeEquivalentTo("a", "b");
    }

    [Theory]
    [InlineData("lead tutor", "LEAD_TUTOR")]
    [InlineData("lead-tutor", "lead tutor")]
    [InlineData("LEAD_TUTOR", "Lead-Tutor")]
    public void TheSameRoleWordsMustCarryTheSameTimeConstraint(string predicate, string relationship)
    {
        var job = Filing(Row("job", "Jules", "teaches", "maths"), "Jules", IdentityFactRole.Subject);
        var edge = new RecalledRelationship
        {
            SourceName = "Sam", TargetName = "Jules",
            Relationship = new Relationship
            {
                RelationshipId = "r", RelationshipType = relationship, SourceEntityId = "Sam", TargetEntityId = "Jules",
                Confidence = 1, CreatedAtUtc = Start.AddYears(1)
            }
        };
        const string query = "What did Sam's lead tutor teach in 2022?";
        var role = Row("role", "Sam", predicate, "Jules") with { ValidFrom = Start.AddYears(1) };
        PeriodIdentityFact[] History(Fact fact) =>
            [job, Filing(fact, "Sam", IdentityFactRole.Subject), Filing(fact, "Jules", IdentityFactRole.Object)];
        var rejected = Follow(query, Year, [], [job], [edge], 4, 3, History(role));
        rejected.Links.Should().BeEmpty();
        rejected.Facts.Should().BeEmpty();
        var otherRole = Follow(query, Year, [], [job], [edge], 4, 3, History(role with { Predicate = "tutor" }));
        otherRole.Facts.Should().ContainSingle().Which.Should().Be(job.Fact);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void IdentityExpansionOfARoleSeedRequiresAnOverlappingBoundHolder(bool bound, bool independent)
    {
        var role = Row("role", "Sam", "tutor", "Jules") with { ValidUntil = Start.AddMonths(3) };
        var job = Row("job", "Jules", "teaches", "maths") with { ValidFrom = role.ValidUntil };
        var extra = Row("seed", "Jules", "speaks", "French");
        var rows = new List<PeriodIdentityFact>
        {
            Filing(role, "Jules", IdentityFactRole.Object), Filing(job, "Jules", IdentityFactRole.Subject),
            Filing(extra, "Jules", IdentityFactRole.Subject)
        };
        if (bound) rows.Add(Filing(role, "Sam", IdentityFactRole.Subject));
        var facts = ExpandFacts("What did Sam's tutor teach in 2022?", Year,
            independent ? [role, extra] : [role], rows, 0, 0, 4);
        facts.Contains(job).Should().Be(independent);
        facts.Contains(extra).Should().Be(bound || independent);
        facts.Should().Contain(role);
    }

    [Fact]
    public void PendingSecondHolderDoesNotMakeTheFirstUnique()
    {
        var first = Filing(Row("a", "user", "tutor", "Jo"), "Jo", IdentityFactRole.Object);
        var other = Filing(Row("b", "user", "tutor", "Kay"), "Kay", IdentityFactRole.Object) with { Pending = true };
        var job = Filing(Row("job", "Jo", "teaches", "maths"), "Jo", IdentityFactRole.Subject);
        ExpandFacts("What did my tutor teach in 2022?", Year, [], [first, other, job], 4, 0, 0)
            .Should().Equal(first.Fact);
    }

    [Fact]
    public void ARelationshipCapDoesNotTurnTwoHoldersIntoOne()
    {
        var job = Filing(Row("job", "Jules", "teaches", "maths"), "Jules", IdentityFactRole.Subject);
        RecalledRelationship Edge(string target) => new()
        {
            SourceName = "Sam", TargetName = target,
            Relationship = new Relationship
            {
                RelationshipId = target, RelationshipType = "TUTOR", SourceEntityId = "Sam", TargetEntityId = target,
                Confidence = 1, CreatedAtUtc = Start.AddYears(1)
            }
        };
        var result = Follow("What did Sam's tutor teach in 2022?", Year, [], [job],
            [Edge("Jules"), Edge("Kim")], 4, 1);
        result.Links.Should().ContainSingle();
        result.Facts.Should().BeEmpty();
    }

    private static RecalledRelationship Tutor(string source, string target) => new()
    {
        SourceName = "Sam", TargetName = target,
        Relationship = new Relationship
        {
            RelationshipId = source + target, RelationshipType = "TUTOR", SourceEntityId = source,
            TargetEntityId = target, Confidence = 1, CreatedAtUtc = Start.AddYears(1)
        }
    };

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 0)]
    [InlineData(true, -1)]
    [InlineData(false, -1)]
    public void TheRoleAndItsEdgeMustOverlapTheDetailEvenViaASeed(bool viaSeed, int offset)
    {
        var role = Row("a", "Sam", "tutor", "Jules");
        var end = Start.AddMonths(3);
        var detail = Row("job", "Jules", "teaches", "maths") with { ValidFrom = end.AddTicks(offset) };
        PeriodIdentityFact[] rows = [Filing(role, "Sam", IdentityFactRole.Subject),
            Filing(role, "Jules", IdentityFactRole.Object), Filing(detail, "Jules", IdentityFactRole.Subject)];
        var edge = Tutor("Sam", "Jules");
        edge = edge with { Relationship = edge.Relationship with { ValidUntil = end } };
        var result = PeriodEvidence.Resolve("What did Sam's tutor teach in 2022?", Year,
            viaSeed ? [role] : [], rows, viaSeed ? 0 : 4, 0, viaSeed ? 4 : 0, [edge], 4, 4, rows);
        result.Facts.Contains(detail).Should().Be(offset < 0);
        result.Facts.Should().Contain(role);
        result.Links.Should().ContainSingle();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneObservedSourceCannotResolveTwoSamsOrAPendingSecondHolder(bool namesake)
    {
        var a = Row("a", "Sam", "tutor", "Jules");
        var b = Row("b", "Sam", "tutor", "Kim");
        var job = Row("job", "Jules", "teaches", "maths");
        PeriodIdentityFact[] rows =
        [
            Filing(a, "Sam", IdentityFactRole.Subject), Filing(a, "Jules", IdentityFactRole.Object),
            Filing(b, "Sam", IdentityFactRole.Subject) with { EntityId = namesake ? "Sam2" : "Sam" },
            Filing(b, "Kim", IdentityFactRole.Object) with { Pending = !namesake },
            Filing(job, "Jules", IdentityFactRole.Subject)
        ];
        var result = PeriodEvidence.Resolve("What did Sam's tutor teach in 2022?", Year, [a], rows,
            4, 0, 4, [Tutor("Sam", "Jules")], 4, 4, rows);
        result.Facts.Should().Equal(a);
        if (namesake) result.Links.Should().BeEmpty();
    }

    [Fact]
    public void AnOwnerRoleWithoutASubjectBindingStillVetoesAnEarlierObservation()
    {
        var job = Filing(Row("job", "Jules", "teaches", "maths"), "Jules", IdentityFactRole.Subject);
        var role = Filing(Row("role", "user", "tutor", "Jules") with { ValidFrom = Start.AddYears(1) },
            "Jules", IdentityFactRole.Object);
        var edge = Tutor("owner-id", "Jules") with { SourceName = "I" };
        var result = Follow("What did my tutor teach in 2022?", Year, [], [job], [edge], 4, 4, [job, role]);
        result.Links.Should().BeEmpty();
        result.Facts.Should().BeEmpty();
    }

    [Fact]
    public void AContradictorySecondEdgeCannotChooseTheBoundHolder()
    {
        var role = Row("a", "Sam", "tutor", "Jules");
        var job = Row("job", "Jules", "teaches", "maths");
        PeriodIdentityFact[] rows = [Filing(role, "Sam", IdentityFactRole.Subject),
            Filing(role, "Jules", IdentityFactRole.Object), Filing(job, "Jules", IdentityFactRole.Subject)];
        var result = PeriodEvidence.Resolve("What did Sam's tutor teach in 2022?", Year, [], rows,
            4, 0, 0, [Tutor("Sam", "Jules"), Tutor("Sam", "Kim")], 4, 1, rows);
        result.Facts.Should().Equal(role);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ACalendarDatedRoleCannotStretchToCoverALaterMonth(int months)
    {
        var role = Row("tutor", "Sam", "tutor", "Jo") with { OccurredOn = Start, OccurredOnPrecision = DatePrecision.Month };
        var job = Row("job", "Jo", "teaches", "maths") with { ValidFrom = Start.AddMonths(months).AddDays(3) };
        PeriodIdentityFact[] rows = [Filing(role, "Sam", IdentityFactRole.Subject),
            Filing(role, "Jo", IdentityFactRole.Object), Filing(job, "Jo", IdentityFactRole.Subject)];
        var result = PeriodEvidence.Resolve("What did Sam's tutor teach in 2022?", Year, [], rows,
            4, 0, 0, [Tutor("Sam", "Jo")], 4, 4, rows);
        result.Facts.Contains(job).Should().Be(months == 0);
    }

    [Fact]
    public void EventAdditionsDoNotUseTheRemainingPersonAllowance()
    {
        var anchor = Row("anchor", "Expo", "venue", "West");
        var extra = Row("extra", "Expo", "speaker", "Lee");
        var job = Row("job", "Jules", "teaches", "maths");
        PeriodIdentityFact[] rows = [
            new(anchor, "Expo", "EVENT", ["Expo"], IdentityFactRole.Subject, false),
            new(extra, "Expo", "EVENT", ["Expo"], IdentityFactRole.Subject, false),
            Filing(job, "Jules", IdentityFactRole.Subject)
        ];
        var result = PeriodEvidence.Resolve("What did Sam's tutor teach in 2022?", Year, [anchor], rows,
            1, 1, 0, [Tutor("Sam", "Jules")], 0, 1, rows);
        result.Facts.Should().BeEquivalentTo([anchor, extra, job]);
    }

    [Theory]
    [InlineData("Sam")]
    [InlineData("another-sam")]
    public void AnEdgeTargetCanContestTheSourceNameWithoutAddingANewPerson(string sam)
    {
        var job = Filing(Row("job", "Jules", "teaches", "maths"), "Jules", IdentityFactRole.Subject);
        var other = Tutor("Pat", sam);
        other = other with { SourceName = "Pat", TargetName = "Sam",
            Relationship = other.Relationship with { RelationshipType = "FRIEND" } };
        var result = Follow("What did Sam's tutor teach in 2022?", Year,
            [], [job], [Tutor("Sam", "Jules"), other], 4, 1);
        result.Facts.Contains(job.Fact).Should().Be(sam == "Sam");
        result.Links.Any().Should().Be(sam == "Sam");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASubjectAliasCannotTurnARoleSeedIntoAnIndependentMention(bool edgeEndsFirst)
    {
        var end = Start.AddMonths(3);
        var role = Row("role", "Samuel", "tutor", "Jules") with { ValidUntil = edgeEndsFirst ? null : end };
        var job = Row("job", "Jules", "teaches", "maths") with { ValidFrom = end };
        PeriodIdentityFact[] rows = [
            Filing(role, "Samuel", IdentityFactRole.Subject) with { Names = ["Samuel", "Sam"] },
            Filing(role, "Jules", IdentityFactRole.Object), Filing(job, "Jules", IdentityFactRole.Subject)
        ];
        var edge = Tutor("Samuel", "Jules");
        edge = edge with { SourceName = "Samuel", Relationship = edge.Relationship with { ValidUntil = end } };
        var result = PeriodEvidence.Resolve("What did Sam's tutor teach in 2022?", Year,
            [role], rows, 0, 0, 4, edgeEndsFirst ? [edge] : [], 4, 1, rows);
        result.Facts.Should().Equal(role);
    }

    [Fact]
    public void ASharedRoleShowsBothAssertionsWithoutInferringOneHoldersDetails()
    {
        var a = Filing(Row("a", "user", "tutor", "Kay"), "Kay", IdentityFactRole.Object);
        var b = Filing(Row("b", "user", "tutor", "May"), "May", IdentityFactRole.Object);
        var detail = Filing(Row("c", "Kay", "teaches", "music"), "Kay", IdentityFactRole.Subject);
        var facts = ExpandFacts("Who was my tutor in 2022?", Year, [], [a, b, detail], 8, 0, 0);
        facts.Select(f => f.FactId).Should().BeEquivalentTo("a", "b");
    }

    [Fact]
    public void ADetailCannotBridgeDisjointIntervalsOrUseAnUnrelatedRole()
    {
        var link = Row("link", "user", "friend", "Rita") with { ValidUntil = Start.AddMonths(3) };
        var role = Filing(link, "Rita", IdentityFactRole.Object);
        var work = Filing(Row("job", "Rita", "role", "pilot"), "Rita", IdentityFactRole.Subject);
        var result = ExpandFacts("Did my tutor meet a friend in 2022?", Year, [], [role, work], 8, 0, 0);
        result.Should().BeEmpty();
    }
}
