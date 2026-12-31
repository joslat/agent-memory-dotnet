using System.Reflection;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core;
using AgentMemory.Extraction.Llm;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace AgentMemory.Tests.Unit.Extraction;

/// <summary>
/// The evidence-selection preset as one recipe (PRESET-CONTRACT D1): three halves in two assemblies, a check that says whether a
/// host runs none, all or part of it, a tiers-line leg that is silent unless the preset is used, and one registration call.
/// </summary>
public sealed class EvidenceSelectionPresetCheckTests
{
    private static (MemoryOptions Memory, LlmExtractionOptions Writer, IdentityResolutionOptions Identity) Full() =>
        (MemoryOptions.CreateEvidenceSelection(), new LlmExtractionOptions().ApplyEvidenceSelection(),
            new IdentityResolutionOptions().ApplyEvidenceSelection());

    private static (MemoryOptions Memory, LlmExtractionOptions Writer, IdentityResolutionOptions Identity) Recommended() =>
        (MemoryOptions.CreateRecommended(), new LlmExtractionOptions().ApplyRecommended(), new IdentityResolutionOptions());

    [Fact]
    public void A_host_on_the_recommended_configuration_runs_none_of_it()
    {
        var (memory, writer, identity) = Recommended();
        EvidenceSelectionPreset.Check(memory, writer, identity).Should().Be(
            new EvidenceSelectionStatus(EvidenceSelectionOutcome.None, []), "nothing of the preset is applied");
    }

    [Fact]
    public void All_three_halves_are_the_complete_preset()
    {
        var (memory, writer, identity) = Full();
        var status = EvidenceSelectionPreset.Check(memory, writer, identity);
        status.Outcome.Should().Be(EvidenceSelectionOutcome.Complete);
        status.Differing.Should().BeEmpty();
    }

    [Fact]
    public void The_memory_half_alone_is_partial_and_names_the_writer_and_identity_settings_it_lacks()
    {
        var status = EvidenceSelectionPreset.Check(MemoryOptions.CreateEvidenceSelection(),
            new LlmExtractionOptions().ApplyRecommended(), new IdentityResolutionOptions());
        status.Outcome.Should().Be(EvidenceSelectionOutcome.Partial);
        status.Differing.Should().Contain(["writer.MemoryWriterGatedCandidates", "writer.MemoryWriterUnresolvedMentions",
            "identity.Enabled", "identity.ReadUnresolvedMentions"]);
        status.Differing.Should().NotContain(d => d.StartsWith("memory.", StringComparison.Ordinal));
    }

    [Fact]
    public void One_setting_changed_after_the_preset_is_partial_and_named()
    {
        var (memory, writer, identity) = Full();
        memory = memory with { Recall = memory.Recall with { FactSelectionReader = false } };
        EvidenceSelectionPreset.Check(memory, writer, identity).Should().BeEquivalentTo(
            new EvidenceSelectionStatus(EvidenceSelectionOutcome.Partial, ["memory.Recall.FactSelectionReader"]));
    }

    [Fact]
    public void One_of_the_presets_switches_turned_on_by_itself_is_not_taken_for_the_preset()
    {
        var (memory, writer, identity) = Recommended();
        memory = memory with { Recall = memory.Recall with { PastConversationMessages = 10 } };
        EvidenceSelectionPreset.Check(memory, writer, identity).Outcome.Should().Be(EvidenceSelectionOutcome.None);
    }

    [Fact]
    public void Host_identity_keys_on_top_of_the_preset_keep_it_complete()
    {
        var (memory, writer, identity) = Full();
        identity.Policies["PERSON"] = identity.Policies["PERSON"] with { IdentityProperties = ["email"] };
        EvidenceSelectionPreset.Check(memory, writer, identity).Outcome.Should().Be(EvidenceSelectionOutcome.Complete);
    }

    [Fact]
    public void Every_setting_a_half_changes_is_checked()
    {
        // Guards the list against drift: a setting the three methods change later must be added to the check.
        var (memory, writer, identity) = Full();
        var (baseMemory, baseWriter, baseIdentity) = Recommended();
        var changed = new List<string>();
        foreach (var property in typeof(MemoryOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.PropertyType.IsClass || property.PropertyType.Namespace != typeof(MemoryOptions).Namespace) continue;
            changed.AddRange(Scalars($"memory.{property.Name}", property.GetValue(memory), property.GetValue(baseMemory)));
        }
        changed.AddRange(Scalars("writer", writer, baseWriter));
        changed.AddRange(Scalars("identity", identity, baseIdentity));
        EvidenceSelectionPreset.Settings.Should().Contain(changed);
        EvidenceSelectionPreset.Settings.Should().Contain(["identity.Policies[PERSON]", "identity.Policies[OBJECT]"]);
    }

    private static IEnumerable<string> Scalars(string prefix, object? preset, object? start)
    {
        if (preset is null || start is null) yield break;
        foreach (var property in preset.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || !IsScalar(property.PropertyType)) continue;
            if (!Equals(property.GetValue(preset), property.GetValue(start))) yield return $"{prefix}.{property.Name}";
        }
    }

    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal) || type == typeof(TimeSpan);
    }

    private static ServiceProvider Provider(Action<LlmExtractionOptions> writer, Action<IdentityResolutionOptions>? identity,
        MemoryOptions memory, ILoggerProvider? logs = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => { if (logs is not null) b.AddProvider(logs); });
        services.AddSingleton(Substitute.For<IChatClient>());
        services.AddAgentMemoryCore(memory);
        services.AddLlmExtraction(writer);
        if (identity is not null) services.Configure(identity);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Without_the_preset_the_tiers_line_has_no_evidence_selection_leg()
    {
        using var provider = Provider(w => w.ApplyRecommended(), null, MemoryOptions.CreateRecommended());
        provider.GetRequiredService<IMemoryTiers>().Line().Should().NotContain(EvidenceSelectionPreset.Name);
    }

    [Fact]
    public void With_the_whole_preset_the_tiers_line_says_complete()
    {
        using var provider = Provider(w => w.ApplyEvidenceSelection(), i => i.ApplyEvidenceSelection(),
            MemoryOptions.CreateEvidenceSelection());
        provider.GetRequiredService<IMemoryTiers>().Line().Should().Contain("evidence-selection: complete (version 1)");
    }

    [Fact]
    public void With_half_a_preset_the_tiers_line_says_partial_and_one_warning_is_logged()
    {
        var logs = new CollectingLoggerProvider();
        using var provider = Provider(w => w.ApplyRecommended(), null, MemoryOptions.CreateEvidenceSelection(), logs);
        var tiers = provider.GetRequiredService<IMemoryTiers>();
        tiers.Line().Should().Contain("evidence-selection: partial (differs: writer.");
        tiers.Line();
        logs.Warnings.Should().ContainSingle().Which.Should().Contain("Only part of the evidence-selection preset is applied");
    }

    [Fact]
    public async Task One_call_registers_the_complete_preset_and_identity_adjudication()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNeo4jAgentMemoryEvidenceSelection(neo4j => neo4j.Uri = "bolt://localhost:7687",
            _ => Substitute.For<IChatClient>(), configureIdentity: i => i.Policies["PERSON"] = i.Policies["PERSON"] with
            {
                IdentityProperties = ["email"],
            });
        await using var provider = services.BuildServiceProvider();
        EvidenceSelectionPreset.Check(provider.GetRequiredService<IOptions<MemoryOptions>>().Value,
                provider.GetRequiredService<IOptions<LlmExtractionOptions>>().Value,
                provider.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value)
            .Outcome.Should().Be(EvidenceSelectionOutcome.Complete);
        provider.GetService<IIdentityAdjudicator>().Should().NotBeNull();
        provider.GetRequiredService<IOptions<IdentityResolutionOptions>>().Value.Policies["PERSON"].IdentityProperties
            .Should().Equal("email");
    }

    [Fact]
    public void One_call_refuses_an_adjudicator_that_cannot_take_the_readers_together()
    {
        var act = () => new ServiceCollection().AddNeo4jAgentMemoryEvidenceSelection(_ => { },
            _ => Substitute.For<IChatClient>(), adjudicatorMaxInFlight: 2);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    private sealed class CollectingLoggerProvider : ILoggerProvider
    {
        public List<string> Warnings { get; } = [];
        public ILogger CreateLogger(string categoryName) => new Logger(this);
        public void Dispose() { }

        private sealed class Logger(CollectingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (logLevel == LogLevel.Warning) lock (owner.Warnings) owner.Warnings.Add(formatter(state, exception));
            }
        }
    }
}
