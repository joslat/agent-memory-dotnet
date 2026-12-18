using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using AgentMemory.Neo4j.Repositories;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Neo4j.Driver;

namespace AgentMemory.Tests.Unit.Repositories;

/// <summary>ILC-33: the person reads are bounded and refuse a store without identity storage before any query.</summary>
public sealed class PersonDetailBoundaryTests
{
    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, true, true, false)]
    public async Task Spaced_previous_role_uses_one_bounded_withdrawal_query_only_on_the_enabled_path(
        bool extension, bool prior, bool previous, bool spaced, bool enabled = true)
    {
        var runner = Substitute.For<INeo4jTransactionRunner>();
        var db = Substitute.For<IAsyncQueryRunner>();
        db.RunAsync(Arg.Any<string>(), Arg.Any<object>()).Returns(Task.FromException<IResultCursor>(new OperationCanceledException()));
        runner.ReadAsync(Arg.Any<Func<IAsyncQueryRunner, Task<IReadOnlyList<WithdrawnStatement>>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<IAsyncQueryRunner, Task<IReadOnlyList<WithdrawnStatement>>>>()(db));
        var options = new Neo4jOptions();
        if (extension) options.Extensions.Add("identity-evidence");
        var identity = new IdentityResolutionOptions
        {
            Enabled = enabled, ConfirmPeopleByPriorFact = prior, ConfirmPeopleByPreviousRole = previous
        };
        var messages = new Neo4jMessageRepository(runner, NullLogger<Neo4jMessageRepository>.Instance,
            Options.Create(options), identity: Options.Create(identity));
        var turn = new Message
        {
            MessageId = "one", ConversationId = "conversation", SessionId = "session", Role = "user",
            Content = spaced ? "That same aunt, Tess Rowe, paints  roses." : "That same aunt, Tess Rowe, paints roses.",
            TimestampUtc = DateTimeOffset.UtcNow
        };
        Func<Task> read = () => messages.ReadWithdrawnStatementsAsync([turn], "owner", turn.TimestampUtc, null);
        await read.Should().ThrowAsync<OperationCanceledException>();
        var statement = (string)db.ReceivedCalls().Single().GetArguments()[0]!;
        if (enabled && extension && prior && previous && spaced)
            statement.Should().NotBe(MessageQueries.WithdrawnStatements);
        else
            statement.Should().Be(MessageQueries.WithdrawnStatements);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Correction_announcement_needs_the_entire_writer_configuration(bool extension, bool prior, bool enabled)
    {
        var runner = Substitute.For<INeo4jTransactionRunner>();
        var db = Substitute.For<IAsyncQueryRunner>();
        db.RunAsync(Arg.Any<string>(), Arg.Any<object>()).Returns(Task.FromException<IResultCursor>(new OperationCanceledException()));
        runner.ReadAsync(Arg.Any<Func<IAsyncQueryRunner, Task<IReadOnlyList<WithdrawnStatement>>>>(), Arg.Any<CancellationToken>())
            .Returns(c => c.Arg<Func<IAsyncQueryRunner, Task<IReadOnlyList<WithdrawnStatement>>>>()(db));
        var options = new Neo4jOptions();
        if (extension) options.Extensions.Add("identity-evidence");
        var memory = new MemoryOptions();
        memory.Extraction.BitemporalChanges = memory.Extraction.RequireSameSubjectForWriterReplacements = true;
        memory.Extraction.QualifyWriterReplacementsByRole = enabled;
        var messages = new Neo4jMessageRepository(runner, NullLogger<Neo4jMessageRepository>.Instance, Options.Create(options),
            identity: Options.Create(new IdentityResolutionOptions { ConfirmPeopleByPriorFact = prior }),
            memoryOptions: Options.Create(memory));
        var now = DateTimeOffset.UtcNow;
        var turn = new Message { MessageId = "one", ConversationId = "conversation", SessionId = "session",
            Role = "user", Content = "A correction. Mia Vale's daughter Tess Rowe paints roses.", TimestampUtc = now };
        Func<Task> read = () => messages.ReadWithdrawnStatementsAsync([turn], "owner", now, null);
        await read.Should().ThrowAsync<OperationCanceledException>();
        var args = db.ReceivedCalls().Single().GetArguments();
        var active = extension && prior && enabled;
        args[0].Should().Be(active ? MessageQueries.WithCorrectionLeads(false) : MessageQueries.WithdrawnStatements);
        (args[1]!.GetType().GetProperty("leads") is not null).Should().Be(active);
    }

    [Fact]
    public async Task Identity_storage_alone_keeps_the_single_statement_withdrawal_read()
    {
        var runner = Substitute.For<INeo4jTransactionRunner, INeo4jSingleStatementReader>();
        var options = new Neo4jOptions();
        options.Extensions.Add("identity-evidence");
        var messages = new Neo4jMessageRepository(runner, NullLogger<Neo4jMessageRepository>.Instance, Options.Create(options));
        var now = DateTimeOffset.UtcNow;
        var turn = new Message { MessageId = "one", ConversationId = "conversation", SessionId = "session",
            Role = "user", Content = "Mia Vale's coach Tess Rowe paints roses.", TimestampUtc = now };
        await messages.ReadWithdrawnStatementsAsync([turn], "owner", now, null);
        runner.ReceivedCalls().Select(call => call.GetMethodInfo().Name).Should().Equal("ReadSingleAsync");
    }

    private static (Neo4jFactRepository Repository, INeo4jTransactionRunner Runner) Create(bool enabled = true)
    {
        var tx = Substitute.For<INeo4jTransactionRunner>(); var options = new Neo4jOptions();
        if (enabled) options.Extensions.Add("identity-evidence");
        return (new(tx, NullLogger<Neo4jFactRepository>.Instance, neo4jOptions: Options.Create(options)), tx);
    }

    [Fact]
    public async Task Ranked_relations_need_an_owner_an_enabled_store_and_a_bounded_set_before_reading()
    {
        var (off, offTx) = Create(false);
        var now = DateTimeOffset.UtcNow;
        var link = new Fact { FactId = "link", Subject = "Mia Vale", Predicate = "coach", Object = "Tess Rowe",
            OwnerId = "owner", Confidence = 1, CreatedAtUtc = now };
        (await off.ReadIntroducedActivitiesAsync(link, "person", ["a"], "owner", now)).Should().BeEmpty();
        (await off.ReadSettledPersonHitsAsync(["a"], [], "owner", now)).Should().BeEmpty();
        (await off.ReadLivePersonHitsAsync([], ["a"], "owner", now)).Should().BeEmpty();
        (await off.ReadContestedRoleIdsAsync(["a"], "owner", now)).Should().BeEmpty();
        (await off.ReadUnfiledRoleActionsAsync([link], link.Subject, "aunt", "owner", now, ReviewedActionCheck.Single))
            .Should().BeEmpty();
        offTx.ReceivedCalls().Should().BeEmpty();
        var (on, onTx) = Create();
        (await on.ReadUnfiledRoleActionsAsync([link], link.Subject, "aunt", " ", now, ReviewedActionCheck.Single))
            .Should().BeEmpty();
        (await on.ReadUnfiledRoleActionsAsync([link], link.Subject, "aunt", "else", now, ReviewedActionCheck.Single))
            .Should().BeEmpty();
        (await on.ReadUnfiledRoleActionsAsync([link], link.Subject, "coach", "owner", now, ReviewedActionCheck.Single))
            .Should().BeEmpty();
        (await on.ReadUnfiledRoleActionsAsync([], link.Subject, "aunt", "owner", now, ReviewedActionCheck.Single))
            .Should().BeEmpty();
        (await on.ReadUnfiledRoleActionsAsync(Enumerable.Repeat(link, 65).ToArray(), link.Subject, "aunt", "owner", now,
            ReviewedActionCheck.Single)).Should().BeEmpty();
        await on.Invoking(r => r.ReadUnfiledRoleActionsAsync([link], link.Subject, "aunt", "owner", now,
            ReviewedActionCheck.Single, new CancellationToken(true))).Should().ThrowAsync<OperationCanceledException>();
        (await on.ReadSettledPersonHitsAsync([], [], "owner", now)).Should().BeEmpty();
        (await on.ReadLivePersonHitsAsync([], [], "owner", now)).Should().BeEmpty();
        (await on.ReadLivePersonHitsAsync(["role"], ["role"], "owner", now)).Should().BeEmpty();
        (await on.ReadLivePersonHitsAsync([], ["a"], " ", now)).Should().BeEmpty();
        (await on.ReadLivePersonHitsAsync(["role"], Enumerable.Range(0, 64).Select(i => "a" + i).ToArray(), "owner", now))
            .Should().BeEmpty();
        await on.Invoking(r => r.ReadLivePersonHitsAsync([], ["a"], "owner", now, cancellationToken: new CancellationToken(true)))
            .Should().ThrowAsync<OperationCanceledException>();
        (await on.ReadIntroducedActivitiesAsync(link, "person", [], "owner", now)).Should().BeEmpty();
        (await on.ReadIntroducedActivitiesAsync(link, "person", ["a"], "other", now)).Should().BeEmpty();
        (await on.ReadIntroducedActivitiesAsync(link, "person", [link.FactId], "owner", now)).Should().BeEmpty();
        (await on.ReadIntroducedActivitiesAsync(link, " ", ["a"], "owner", now)).Should().BeEmpty();
        (await on.ReadIntroducedActivitiesAsync(link, "person", Enumerable.Range(0, 64).Select(i => "a" + i).ToArray(),
            "owner", now)).Should().BeEmpty();
        await on.Invoking(r => r.ReadIntroducedActivitiesAsync(link, "person", ["a"], "owner", now, new CancellationToken(true)))
            .Should().ThrowAsync<OperationCanceledException>();
        (await on.ReadContestedRoleIdsAsync([], "owner", now)).Should().BeEmpty();
        (await on.ReadContestedRoleIdsAsync(["a"], " ", now)).Should().BeEmpty();
        (await on.ReadContestedRoleIdsAsync(Enumerable.Range(0, 65).Select(i => i.ToString()).ToArray(),
            "owner", now)).Should().BeEmpty();
        await on.Invoking(r => r.ReadContestedRoleIdsAsync(["a"], "owner", now, new CancellationToken(true)))
            .Should().ThrowAsync<OperationCanceledException>();
        (await on.ReadSettledPersonHitsAsync(["a"], [], " ", now)).Should().BeEmpty();
        (await on.ReadSettledPersonHitsAsync(["role"], Enumerable.Range(0, 64).Select(i => "a" + i).ToArray(), "owner", now))
            .Should().BeEmpty();
        await on.Invoking(r => r.ReadSettledPersonHitsAsync(["a"], [], "owner", now, new CancellationToken(true)))
            .Should().ThrowAsync<OperationCanceledException>();
        onTx.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Out_of_range_inputs_fail_before_a_query()
    {
        var (repository, tx) = Create();
        await repository.Invoking(r => r.GetPersonIdentitiesAsync(1001, null)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetPersonDetailsAsync(["a", "b", "c", "d"], [], 8, null)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetPersonDetailsAsync(["a"], [], 65, null)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetPersonDetailsAsync(["a"], Enumerable.Range(0, 513).Select(i => "x" + i).ToArray(), 8, null))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetPersonDetailsAsync([" "], [], 8, null)).Should().ThrowAsync<ArgumentException>();
        tx.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Nothing_asked_starts_no_transaction_even_without_the_schema()
    {
        var (repository, tx) = Create(false);
        (await repository.GetPersonIdentitiesAsync(0, null)).Should().BeEmpty();
        (await repository.GetPersonDetailsAsync([], [], 8, null)).Should().BeEmpty();
        (await repository.GetPersonDetailsAsync(["a"], [], 0, null)).Should().BeEmpty();
        tx.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Missing_schema_is_explicit_instead_of_returning_silent_empty_success()
    {
        var (repository, tx) = Create(false);
        await repository.Invoking(r => r.GetPersonIdentitiesAsync(1000, null)).Should().ThrowAsync<NotSupportedException>();
        await repository.Invoking(r => r.GetPersonDetailsAsync(["a"], [], 8, null)).Should().ThrowAsync<NotSupportedException>();
        tx.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Caller_cancellation_does_not_open_a_transaction()
    {
        var (repository, tx) = Create();
        await repository.Invoking(r => r.GetPersonIdentitiesAsync(1000, null, new CancellationToken(true))).Should().ThrowAsync<OperationCanceledException>();
        await repository.Invoking(r => r.GetPersonDetailsAsync(["a"], [], 8, null, new CancellationToken(true))).Should().ThrowAsync<OperationCanceledException>();
        tx.ReceivedCalls().Should().BeEmpty();
    }

    // PEOPLE-READ-FEWER: the two reads recall now takes keep the same bounds and refusals.

    [Fact]
    public async Task The_names_page_and_the_named_read_are_bounded_before_a_query()
    {
        var (repository, tx) = Create();
        await repository.Invoking(r => r.GetPersonNamesPageAsync(1001, null)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetNamedPersonDetailsAsync(Enumerable.Range(0, 17).Select(i => "p" + i).ToArray(), [], 8, null))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetNamedPersonDetailsAsync(["a"], [], 65, null)).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetNamedPersonDetailsAsync(["a"], Enumerable.Range(0, 513).Select(i => "x" + i).ToArray(), 8, null))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
        await repository.Invoking(r => r.GetNamedPersonDetailsAsync([" "], [], 8, null)).Should().ThrowAsync<ArgumentException>();
        tx.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task The_new_reads_ask_nothing_of_a_store_when_nothing_is_asked_and_refuse_one_without_the_schema()
    {
        var (off, offTx) = Create(false);
        (await off.GetPersonNamesPageAsync(0, null)).People.Should().BeEmpty();
        (await off.GetNamedPersonDetailsAsync([], [], 8, null)).NamedIds.Should().BeEmpty();
        (await off.GetNamedPersonDetailsAsync(["a"], [], 0, null)).Facts.Should().BeEmpty();
        offTx.ReceivedCalls().Should().BeEmpty();
        await off.Invoking(r => r.GetPersonNamesPageAsync(1000, null)).Should().ThrowAsync<NotSupportedException>();
        await off.Invoking(r => r.GetNamedPersonDetailsAsync(["a"], [], 8, null)).Should().ThrowAsync<NotSupportedException>();
        var (on, onTx) = Create();
        await on.Invoking(r => r.GetPersonNamesPageAsync(1000, null, new CancellationToken(true))).Should().ThrowAsync<OperationCanceledException>();
        await on.Invoking(r => r.GetNamedPersonDetailsAsync(["a"], [], 8, null, new CancellationToken(true))).Should().ThrowAsync<OperationCanceledException>();
        onTx.ReceivedCalls().Should().BeEmpty();
    }
}
