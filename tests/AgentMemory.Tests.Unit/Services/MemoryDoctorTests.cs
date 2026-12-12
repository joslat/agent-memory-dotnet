using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Cli.Commands;
using AgentMemory.Core.Resolution;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace AgentMemory.Tests.Unit.Services;

/// <summary>TOOL-doctor: each check, present and absent, against a fake store, this host's options and its services.</summary>
public sealed class MemoryDoctorTests
{
    private readonly IMemoryDoctorStore _store = Substitute.For<IMemoryDoctorStore>();
    private readonly IMemoryIntegrityService _integrity = Substitute.For<IMemoryIntegrityService>();
    private readonly IIdentityDecisionRepository _decisions = Substitute.For<IIdentityDecisionRepository>();
    private readonly IMemoryTiers _tiers = Substitute.For<IMemoryTiers>();
    private TimeSpan _read = TimeSpan.FromMilliseconds(2);

    public MemoryDoctorTests()
    {
        _store.ServerAsync(Arg.Any<CancellationToken>()).Returns("Neo4j Kernel 5.26.0 (community)");
        _store.TimeOneReadAsync(Arg.Any<CancellationToken>()).Returns(_ => _read);
        _store.TextCreationTimesAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(0L);
        _store.OpenProposalsInStoreAsync(Arg.Any<CancellationToken>()).Returns(0L);
        _integrity.CheckAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(Integrity());
        _decisions.IsEnabled.Returns(true);
        _decisions.CountPendingAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(0L);
        _tiers.Describe().Returns([new MemoryTier(MemoryTiers.Storage, "writer + update judge"), new MemoryTier(MemoryTiers.Identity, "evidence-based")]);
    }

    private static MemoryIntegrityReport Integrity(params (string Id, string Severity, long Violations)[] broken) => new()
    {
        CheckedAtUtc = DateTimeOffset.UnixEpoch,
        Rules = [new() { Id = "owner.edge-endpoints", Description = "No edge joins two owners' memories", Severity = MemoryIntegrityRule.Error, Violations = 0 },
            .. broken.Select(b => new MemoryIntegrityRule { Id = b.Id, Description = "A rule", Severity = b.Severity, Violations = b.Violations })]
    };

    private Neo4jMemoryDoctor Doctor(MemoryOptions? memory = null, Neo4jOptions? neo4j = null, bool identityStore = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton(_integrity);
        services.AddSingleton(_tiers);
        if (identityStore) services.AddSingleton(_decisions);
        return new(_store, Options.Create(memory ?? new MemoryOptions()), Options.Create(neo4j ?? new Neo4jOptions()), services.BuildServiceProvider());
    }

    private static MemoryDoctorFinding? Find(MemoryDoctorReport report, string id) => report.Findings.SingleOrDefault(f => f.Id == id);

    [Fact]
    public async Task The_defaults_set_no_trap_and_a_healthy_store_has_no_warning()
    {
        var report = await Doctor().CheckAsync(new());
        report.Healthy.Should().BeTrue();
        report.Findings.Should().NotContain(f => f.Severity != MemoryDoctorSeverity.Info);
        Find(report, "database.round-trip")!.Message.Should().Contain("Neo4j Kernel 5.26.0").And.Contain("2.0 ms");
        Find(report, "tier.identity")!.Message.Should().Be("identity: evidence-based");
        Find(report, "store.integrity")!.Message.Should().Contain("All 1 integrity rules hold");
        Find(report, "store.open-proposals")!.Count.Should().Be(0);
    }

    [Fact]
    public async Task The_round_trip_is_timed_after_a_warm_up_and_a_far_store_is_a_warning()
    {
        _read = TimeSpan.FromMilliseconds(40);
        var report = await Doctor().CheckAsync(new() { RoundTripSamples = 5 });
        await _store.Received(8).TimeOneReadAsync(Arg.Any<CancellationToken>());
        var trip = Find(report, "database.round-trip")!;
        trip.Severity.Should().Be(MemoryDoctorSeverity.Warning);
        trip.Message.Should().Contain("40.0 ms").And.Contain("5 reads");
        trip.Fix.Should().Contain("nearer the host");
    }

    [Fact]
    public async Task An_unreachable_database_is_an_error_and_nothing_else_is_read()
    {
        _store.ServerAsync(Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("connection refused"));
        var report = await Doctor().CheckAsync(new());
        report.Healthy.Should().BeFalse();
        report.Findings.Should().ContainSingle().Which.Id.Should().Be("database.unreachable");
        await _integrity.DidNotReceiveWithAnyArgs().CheckAsync(default, default);
    }

    [Theory]
    [InlineData(IdentityActivation.NoConfirmer)]
    [InlineData(IdentityActivation.NoConfirmingPolicy)]
    public async Task Identity_with_nothing_that_can_confirm_a_repeat_is_a_trap(string why)
    {
        _tiers.Describe().Returns([new MemoryTier(MemoryTiers.Identity, "evidence-based", $"{why}; {IdentityActivation.EveryMentionNew}")]);
        var trap = Find(await Doctor().CheckAsync(new()), "trap.identity-nothing-confirms");
        trap.Should().NotBeNull();
        trap!.Severity.Should().Be(MemoryDoctorSeverity.Warning);
        trap.Message.Should().Contain(why);
        trap.Fix.Should().Contain("adjudicator");
    }

    [Fact]
    public async Task Recall_waiting_for_its_read_note_is_a_trap_unless_the_queue_or_the_deferred_write_takes_it()
    {
        Find(await Doctor(new MemoryOptions { UseAccessTrackingQueue = false }).CheckAsync(new()), "trap.read-notes-waited-for")
            .Should().NotBeNull();
        Find(await Doctor(new MemoryOptions { UseAccessTrackingQueue = false, DeferAccessTracking = true }).CheckAsync(new()),
            "trap.read-notes-waited-for").Should().BeNull();
    }

    [Fact]
    public async Task No_idle_connection_check_is_a_trap()
    {
        Find(await Doctor(neo4j: new Neo4jOptions { ConnectionLivenessCheckTimeout = null }).CheckAsync(new()), "trap.no-idle-check")
            .Should().NotBeNull();
        Find(await Doctor(neo4j: new Neo4jOptions { ConnectionLivenessCheckTimeout = TimeSpan.Zero }).CheckAsync(new()), "trap.no-idle-check")
            .Should().NotBeNull();
    }

    [Fact]
    public async Task A_broken_integrity_rule_is_reported_at_its_own_severity()
    {
        _integrity.CheckAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Integrity(("supersession.closed-has-successor", MemoryIntegrityRule.Error, 3), ("recall.memory-has-embedding", MemoryIntegrityRule.Warning, 7)));
        var report = await Doctor().CheckAsync(new() { OwnerId = "ines" });
        report.Healthy.Should().BeFalse();
        Find(report, "store.integrity.supersession.closed-has-successor")!.Should().Match<MemoryDoctorFinding>(f =>
            f.Severity == MemoryDoctorSeverity.Error && f.Count == 3 && f.Fix!.Contains("--owner ines"));
        Find(report, "store.integrity.recall.memory-has-embedding")!.Severity.Should().Be(MemoryDoctorSeverity.Warning);
        Find(report, "store.integrity").Should().BeNull();
    }

    [Fact]
    public async Task Open_proposals_are_counted_for_the_owner_or_the_whole_store()
    {
        _decisions.CountPendingAsync("ines", Arg.Any<CancellationToken>()).Returns(4L);
        _store.OpenProposalsInStoreAsync(Arg.Any<CancellationToken>()).Returns(11L);
        var owner = Find(await Doctor().CheckAsync(new() { OwnerId = "ines" }), "store.open-proposals")!;
        owner.Count.Should().Be(4);
        owner.Fix.Should().Be("Review them (IIdentityDecisionRepository.ListPendingAsync, ReviewAsync).");
        Find(await Doctor().CheckAsync(new()), "store.open-proposals")!.Count.Should().Be(11);
        Find(await Doctor(identityStore: false).CheckAsync(new()), "store.open-proposals")!.Message.Should().Contain("not enabled");
    }

    [Fact]
    public async Task Creation_times_stored_as_text_point_to_the_one_off_conversion()
    {
        _store.TextCreationTimesAsync("ines", Arg.Any<CancellationToken>()).Returns(12L);
        var text = Find(await Doctor().CheckAsync(new() { OwnerId = "ines" }), "store.text-creation-times")!;
        text.Severity.Should().Be(MemoryDoctorSeverity.Warning);
        text.Count.Should().Be(12);
        text.Fix.Should().Contain("SET e.created_at = datetime(e.created_at)");
    }

    [Fact]
    public async Task A_check_that_cannot_run_says_why_and_the_rest_still_runs()
    {
        _integrity.CheckAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("index offline"));
        var report = await Doctor().CheckAsync(new());
        Find(report, "store.integrity")!.Message.Should().Contain("Could not be checked").And.Contain("index offline");
        Find(report, "store.open-proposals").Should().NotBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public async Task The_sample_count_is_bounded(int samples)
    {
        var act = () => Doctor().CheckAsync(new() { RoundTripSamples = samples });
        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task The_command_prints_each_finding_with_its_fix_and_fails_only_on_an_error()
    {
        var doctor = Substitute.For<IMemoryDoctor>();
        doctor.CheckAsync(Arg.Any<MemoryDoctorRequest>(), Arg.Any<CancellationToken>()).Returns(new MemoryDoctorReport
        {
            Findings = [new() { Id = "trap.no-idle-check", Severity = MemoryDoctorSeverity.Warning, Message = "off", Fix = "leave it on" }]
        });
        var output = new StringWriter();
        (await new DoctorCommand(doctor, output).ExecuteAsync(null, "5")).Should().Be(0);
        output.ToString().Should().Contain("warn trap.no-idle-check: off").And.Contain("fix: leave it on").And.Contain("doctor: no errors");
        await doctor.Received(1).CheckAsync(Arg.Is<MemoryDoctorRequest>(r => r.RoundTripSamples == 5), Arg.Any<CancellationToken>());
        (await new DoctorCommand(doctor, new StringWriter()).ExecuteAsync(null, "zero")).Should().Be(2);
    }
}
