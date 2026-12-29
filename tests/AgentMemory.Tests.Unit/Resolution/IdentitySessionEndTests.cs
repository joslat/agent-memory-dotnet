using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Core.Resolution;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Resolution;

/// <summary>
/// <see cref="IIdentitySessionEnd"/> is the one call a host makes when a conversation session ends: the held-record pass for
/// that session, then the copy join, each only when its option is on (a pass that is off is null).
/// </summary>
public sealed class IdentitySessionEndTests
{
    private static IdentitySessionEnd Build(IHeldRecordPass? held, ICopyJoinPass? copy) => new(held, copy);

    [Fact]
    public async Task Both_passes_off_returns_both_null_and_does_nothing()
    {
        var report = await Build(null, null).RunAsync("o", "s");

        report.HeldPass.Should().BeNull();
        report.CopyJoin.Should().BeNull();
    }

    [Fact]
    public async Task Held_only_runs_the_held_pass_for_the_owner_and_session()
    {
        var held = Substitute.For<IHeldRecordPass>();
        var expected = new HeldRecordPassReport { Asked = 3, Linked = 1 };
        held.RunAsync("o", "s", Arg.Any<CancellationToken>()).Returns(expected);

        var report = await Build(held, null).RunAsync("o", "s");

        report.HeldPass.Should().BeSameAs(expected);
        report.CopyJoin.Should().BeNull();
        await held.Received(1).RunAsync("o", "s", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Copy_only_runs_the_copy_join_for_the_owner()
    {
        var copy = Substitute.For<ICopyJoinPass>();
        var expected = new CopyJoinPassReport { Considered = 2, Joined = 1 };
        copy.RunAsync("o", Arg.Any<CancellationToken>()).Returns(expected);

        var report = await Build(null, copy).RunAsync("o", "s");

        report.HeldPass.Should().BeNull();
        report.CopyJoin.Should().BeSameAs(expected);
        await copy.Received(1).RunAsync("o", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_held_pass_runs_before_the_copy_join()
    {
        var order = new List<string>();
        var held = Substitute.For<IHeldRecordPass>();
        var copy = Substitute.For<ICopyJoinPass>();
        held.RunAsync("o", "s", Arg.Any<CancellationToken>()).Returns(_ => { order.Add("held"); return new HeldRecordPassReport(); });
        copy.RunAsync("o", Arg.Any<CancellationToken>()).Returns(_ => { order.Add("copy"); return new CopyJoinPassReport(); });

        var report = await Build(held, copy).RunAsync("o", "s");

        order.Should().Equal("held", "copy");
        report.HeldPass.Should().NotBeNull();
        report.CopyJoin.Should().NotBeNull();
    }

    [Fact]
    public async Task A_held_pass_that_throws_propagates_and_the_copy_join_does_not_run()
    {
        var held = Substitute.For<IHeldRecordPass>();
        var copy = Substitute.For<ICopyJoinPass>();
        held.RunAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<HeldRecordPassReport>>(_ => throw new InvalidOperationException("boom"));

        await FluentActions.Awaiting(() => Build(held, copy).RunAsync("o", "s"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");

        await copy.DidNotReceiveWithAnyArgs().RunAsync(default!, default);
    }

    [Fact]
    public async Task A_cancelled_token_propagates()
    {
        var held = Substitute.For<IHeldRecordPass>();
        held.RunAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(call => Task.FromCanceled<HeldRecordPassReport>(call.Arg<CancellationToken>()));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await FluentActions.Awaiting(() => Build(held, null).RunAsync("o", "s", cts.Token))
            .Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData("", "s")]
    [InlineData(" ", "s")]
    [InlineData("o", "")]
    [InlineData("o", " ")]
    public async Task An_empty_owner_or_session_is_refused(string owner, string session)
    {
        var held = Substitute.For<IHeldRecordPass>();

        await FluentActions.Awaiting(() => Build(held, null).RunAsync(owner, session)).Should().ThrowAsync<ArgumentException>();

        await held.DidNotReceiveWithAnyArgs().RunAsync(default!, default!, default);
    }

    [Fact]
    public async Task With_the_default_options_the_service_resolves_and_returns_both_null()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentMemoryCore(_ => { });
        services.Configure<IdentityResolutionOptions>(o => o.Enabled = true);
        services.AddSingleton(Substitute.For<IMemoryWriter>());
        services.AddSingleton(Substitute.For<IIdentityDecisionRepository>());
        services.AddSingleton(Substitute.For<IIdentityCandidateProvider>());
        services.AddSingleton(Substitute.For<IEntityRepository>());
        services.AddSingleton(Substitute.For<IFactRepository>());
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var report = await scope.ServiceProvider.GetRequiredService<IIdentitySessionEnd>().RunAsync("o", "s");

        report.HeldPass.Should().BeNull();
        report.CopyJoin.Should().BeNull();
    }
}
