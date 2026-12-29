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
/// The copy-join pass is opt-in (<see cref="CopyJoinPassOptions.Enabled"/>): off, it is not registered, so nothing resolves it and
/// no repository is touched; on, it needs active identity and the stores it joins through.
/// </summary>
public sealed class CopyJoinPassRegistrationTests
{
    private static ServiceProvider Build(Action<IdentityResolutionOptions>? options = null, bool identity = true,
        IIdentityDecisionRepository? repository = null, IEntityRepository? entities = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAgentMemoryCore(_ => { });
        services.Configure<IdentityResolutionOptions>(o => { o.Enabled = identity; options?.Invoke(o); });
        services.AddSingleton(Substitute.For<IMemoryWriter>());
        services.AddSingleton(repository ?? Substitute.For<IIdentityDecisionRepository>());
        services.AddSingleton(Substitute.For<IIdentityCandidateProvider>());
        services.AddSingleton(entities ?? Substitute.For<IEntityRepository>());
        services.AddSingleton(Substitute.For<IFactRepository>());
        services.AddSingleton(Substitute.For<IEmbeddingOrchestrator>());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Off_by_default_nothing_resolves_the_pass_and_nothing_is_touched()
    {
        var repository = Substitute.For<IIdentityDecisionRepository>();
        var entities = Substitute.For<IEntityRepository>();
        using var provider = Build(repository: repository, entities: entities);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<ICopyJoinPass>().Should().BeNull();
        entities.ReceivedCalls().Should().BeEmpty();
        repository.ReceivedCalls().Where(call => call.GetMethodInfo().Name is not ("get_IsEnabled" or "get_SupportsAtomicIngestion"
            or "get_HasActiveWriteTransaction" or "get_SupportsUnresolvedMentions")).Should().BeEmpty();
        new IdentityResolutionOptions().CopyJoinPass.Enabled.Should().BeFalse();
    }

    [Fact]
    public void Enabled_with_identity_active_the_pass_resolves()
    {
        using var provider = Build(o => o.CopyJoinPass.Enabled = true);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<ICopyJoinPass>().Should().BeOfType<CopyJoinPass>();
    }

    [Fact]
    public void Enabled_without_active_identity_nothing_resolves()
    {
        using var provider = Build(o => o.CopyJoinPass.Enabled = true, identity: false);
        using var scope = provider.CreateScope();

        scope.ServiceProvider.GetService<ICopyJoinPass>().Should().BeNull();
    }
}
