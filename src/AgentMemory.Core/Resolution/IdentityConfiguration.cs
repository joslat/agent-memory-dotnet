using System.Collections.ObjectModel;
using AgentMemory.Abstractions.Options;
using Microsoft.Extensions.Options;

namespace AgentMemory.Core.Resolution;

/// <summary>A validated snapshot; asynchronous work never reads mutable host option collections.</summary>
internal sealed record IdentityConfiguration
{
    public bool Enabled { get; private init; }
    public int MaxCandidates { get; private init; }
    public int MaxMentionsPerIngestion { get; private init; }
    public int MaxContextUtf8Bytes { get; private init; }
    public int MaxAdjudicationsPerIngestion { get; private init; }
    public int AdjudicatorMaxOutputTokens { get; private init; }
    public TimeSpan AdjudicationTimeout { get; private init; }
    /// <summary><see cref="IdentityResolutionOptions.OfferRefusedWriterReferences"/>.</summary>
    public bool OfferRefusedWriterReferences { get; private init; }
    /// <summary><see cref="IdentityResolutionOptions.DecideStoredFactEnds"/>.</summary>
    public bool DecideStoredFactEnds { get; private init; }

    /// <summary><see cref="IdentityResolutionOptions.BindStoredFactEnds"/>.</summary>
    public bool BindStoredFactEnds { get; private init; }
    /// <summary><see cref="IdentityResolutionOptions.ReadUnresolvedMentions"/>.</summary>
    public bool ReadUnresolvedMentions { get; private init; }
    /// <summary><see cref="IdentityResolutionOptions.PlaceSharedNames"/>.</summary>
    public bool PlaceSharedNames { get; private init; }
    /// <summary><see cref="IdentityResolutionOptions.KeepMentionsJudgedDifferent"/>.</summary>
    public bool KeepMentionsJudgedDifferent { get; private init; }
    public bool RetainDistinctPersonMentions { get; private init; }
    /// <summary><see cref="IdentityResolutionOptions.FileFactsByNameWord"/>.</summary>
    public bool FileFactsByNameWord { get; private init; }
    /// <summary>The held-record pass (design 41): a snapshot of <see cref="IdentityResolutionOptions.HeldRecordPass"/>; off unless switched on.</summary>
    public HeldRecordPassOptions HeldRecordPass { get; private init; } = new();
    /// <summary>The longest wait for one held-record reader call: the pass's own, or the identity default.</summary>
    public TimeSpan HeldRecordPassTimeout { get; private init; }
    /// <summary>The copy-join pass: a snapshot of <see cref="IdentityResolutionOptions.CopyJoinPass"/>; off unless switched on.</summary>
    public CopyJoinPassOptions CopyJoinPass { get; private init; } = new();
    /// <summary>The new-person review: a snapshot of <see cref="IdentityResolutionOptions.NewPersonReview"/>; off unless switched on.</summary>
    public NewPersonReviewOptions NewPersonReview { get; private init; } = new();
    /// <summary>The longest wait for one new-person review call: the review's own, or the identity default.</summary>
    public TimeSpan NewPersonReviewTimeout { get; private init; }
    /// <summary>The whole decision record (design 44, phase 1): a snapshot of <see cref="IdentityResolutionOptions.WholeRecord"/>; off unless switched on.</summary>
    public WholeRecordOptions WholeRecord { get; private init; } = new();
    /// <summary>The said form of each mention: a snapshot of <see cref="IdentityResolutionOptions.Proof"/>; off unless switched on.</summary>
    public IdentityProofOptions Proof { get; private init; } = new();
    private IReadOnlyDictionary<string, EntityIdentityPolicy> Policies { get; init; } =
        new ReadOnlyDictionary<string, EntityIdentityPolicy>(new Dictionary<string, EntityIdentityPolicy>());
    private static readonly EntityIdentityPolicy DefaultPolicy = new();

    public EntityIdentityPolicy PolicyFor(string type) => Policies.TryGetValue(type, out var policy) ? policy : DefaultPolicy;

    public bool HasIdentityProperties => Policies.Values.Any(policy => policy.IdentityProperties.Count > 0);
    /// <summary>Whether any type may be confirmed by checked context (a writer's reference or the adjudicator's "same").</summary>
    public bool AllowsContextualConfirmation => Policies.Values.Any(policy => policy.AllowContextualConfirmation);
    /// <summary>Whether any type has a name that is unique within a verified namespace.</summary>
    public bool HasUniqueNameNamespace => Policies.Values.Any(policy => policy.UniqueNameNamespace is not null);
    public bool RequiresCaseInsensitiveIdentityNames => Policies.Values.Any(policy => policy.IdentityNameComparison == StringComparison.OrdinalIgnoreCase);
    public bool RequiresContextRootedLookup => Policies.Values.Any(policy => policy.ReviewContextRootedCandidates);

    /// <summary>Captures options that were switched on explicitly (<see cref="IdentityResolutionOptions.Enabled"/> true).</summary>
    public static IdentityConfiguration Capture(IdentityResolutionOptions options) =>
        Capture(options ?? throw new ArgumentNullException(nameof(options)), options.Enabled == true, contextRootedLookup: false);

    /// <summary>
    /// Captures options for a host where identity runs, or not (<see cref="IdentityActivation"/>). Automatic mode
    /// (<see cref="IdentityResolutionOptions.Enabled"/> null) is the measured configuration: the conversational policies
    /// for any of their types the host left unset, nominating context-turn candidates only where the backend can look
    /// them up (<paramref name="contextRootedLookup"/>).
    /// </summary>
    public static IdentityConfiguration Capture(IdentityResolutionOptions options, bool active, bool contextRootedLookup)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!active) return new IdentityConfiguration();
        var errors = new List<string>();
        if (options.MaxMentionsPerIngestion is < 1 or > 256) errors.Add("MaxMentionsPerIngestion must be between 1 and 256.");
        if (options.MaxCandidates is < 1 or > 64) errors.Add("MaxCandidates must be between 1 and 64.");
        if (options.MaxContextUtf8Bytes is < 0 or > 1_048_576) errors.Add("MaxContextUtf8Bytes must be between 0 and 1048576.");
        if (options.MaxAdjudicationsPerIngestion is < 0 or > 64) errors.Add("MaxAdjudicationsPerIngestion must be between 0 and 64.");
        if (options.AdjudicatorMaxOutputTokens is < 1 or > 32_768) errors.Add("AdjudicatorMaxOutputTokens must be between 1 and 32768.");
        if (options.AdjudicationTimeout <= TimeSpan.Zero || options.AdjudicationTimeout > TimeSpan.FromMinutes(5))
            errors.Add("AdjudicationTimeout must be positive and at most five minutes.");
        if (options.ContextTurns is < 0 or > 32) errors.Add("ContextTurns must be between 0 and 32.");
        var held = options.HeldRecordPass ?? new HeldRecordPassOptions();
        if (held.MinCandidates is < 1 or > 5) errors.Add("HeldRecordPass.MinCandidates must be between 1 and 5.");
        if (held.MaxRecordsPerSession is < 1 or > 256) errors.Add("HeldRecordPass.MaxRecordsPerSession must be between 1 and 256.");
        if (held.AdjudicationTimeout is { } heldTimeout && (heldTimeout <= TimeSpan.Zero || heldTimeout > TimeSpan.FromMinutes(5)))
            errors.Add("HeldRecordPass.AdjudicationTimeout must be positive and at most five minutes.");
        if (held.ReasoningEffort is not null && !TryEffort(held.ReasoningEffort, out _))
            errors.Add("HeldRecordPass.ReasoningEffort must be omit, none, low, medium, high or extra-high.");
        var join = options.CopyJoinPass ?? new CopyJoinPassOptions();
        if (join.Types is null || join.Types.Count == 0 || join.Types.Any(string.IsNullOrWhiteSpace))
            errors.Add("CopyJoinPass.Types must name at least one entity type, and no blank one.");
        var review = options.NewPersonReview ?? new NewPersonReviewOptions();
        if (review.Types is null || review.Types.Count == 0 || review.Types.Any(string.IsNullOrWhiteSpace))
            errors.Add("NewPersonReview.Types must name at least one entity type, and no blank one.");
        if (review.MaxPeople is < 1 or > 200) errors.Add("NewPersonReview.MaxPeople must be from 1 to 200.");
        if (review.FactsPerPerson is < 0 or > 20) errors.Add("NewPersonReview.FactsPerPerson must be from 0 to 20.");
        if (review.MaxReviewsPerSession is < 1 or > 400) errors.Add("NewPersonReview.MaxReviewsPerSession must be from 1 to 400.");
        if (review.AdjudicationTimeout is { } reviewTimeout && (reviewTimeout <= TimeSpan.Zero || reviewTimeout > TimeSpan.FromMinutes(5)))
            errors.Add("NewPersonReview.AdjudicationTimeout must be positive and at most five minutes.");
        if (review.ReasoningEffort is not null && !TryEffort(review.ReasoningEffort, out _))
            errors.Add("NewPersonReview.ReasoningEffort must be omit, none, low, medium, high or extra-high.");
        var whole = options.WholeRecord ?? new WholeRecordOptions();
        var policies = new Dictionary<string, EntityIdentityPolicy>(StringComparer.OrdinalIgnoreCase);
        if (options.Policies is null) errors.Add("Policies cannot be null.");
        else foreach (var (type, policy) in options.Policies)
        {
            if (string.IsNullOrWhiteSpace(type) || policy is null)
            {
                errors.Add("Every policy needs a type and a non-null value.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(policy.Version)) errors.Add($"Policy {type} needs a version.");
            if (policy.IdentityProperties is null || policy.IdentityProperties.Any(string.IsNullOrWhiteSpace) ||
                policy.IdentityProperties.Distinct(StringComparer.Ordinal).Count() != policy.IdentityProperties.Count)
                errors.Add($"Policy {type} needs distinct non-empty identity property names.");
            if (!Threshold(policy.FuzzyReviewThreshold) || !Threshold(policy.SemanticReviewThreshold) || !Threshold(policy.ContextReviewThreshold))
                errors.Add($"Policy {type} review thresholds must be finite and in [0,1].");
            if (policy.UniqueNameNamespace is not null && string.IsNullOrWhiteSpace(policy.UniqueNameNamespace))
                errors.Add($"Policy {type} has an empty unique-name namespace.");
            if (policy.CompatibleTypes is null || policy.CompatibleTypes.Any(string.IsNullOrWhiteSpace) ||
                policy.CompatibleTypes.Count > 8 || policy.CompatibleTypes.Distinct(StringComparer.OrdinalIgnoreCase).Count() != policy.CompatibleTypes.Count)
                errors.Add($"Policy {type} supports at most eight distinct non-empty compatible types.");
            if (policy.ContextProperties is null || policy.ContextProperties.Any(string.IsNullOrWhiteSpace) ||
                policy.ContextProperties.Count > 32 || policy.ContextProperties.Distinct(StringComparer.Ordinal).Count() != policy.ContextProperties.Count)
                errors.Add($"Policy {type} supports at most 32 distinct non-empty context properties.");
            if (policy.IdentityNameComparison is not (StringComparison.Ordinal or StringComparison.OrdinalIgnoreCase))
                errors.Add($"Policy {type} identity name comparison must be Ordinal or OrdinalIgnoreCase.");
            var snapshot = policy with
            {
                IdentityProperties = Array.AsReadOnly(policy.IdentityProperties?.ToArray() ?? []),
                CompatibleTypes = Array.AsReadOnly(policy.CompatibleTypes?.ToArray() ?? []),
                ContextProperties = Array.AsReadOnly(policy.ContextProperties?.ToArray() ?? [])
            };
            if (!policies.TryAdd(type, snapshot)) errors.Add($"Entity type {type} is configured more than once ignoring case.");
        }
        if (options.Enabled is null)
            // IBP-2: places and things are opened only when the host opted in, and never for context-rooted review.
            foreach (var (type, policy) in new IdentityResolutionOptions
                         {
                             ConfirmPlacesAndThings = options.ConfirmPlacesAndThings, JoinExactNameThings = options.JoinExactNameThings,
                             ReviewNameWordContainment = options.ReviewNameWordContainment
                         }
                         .ApplyConversationalPolicies().Policies)
                policies.TryAdd(type, policy with { ReviewContextRootedCandidates = contextRootedLookup && policy.ReviewContextRootedCandidates });
        if (errors.Count > 0) throw new OptionsValidationException(nameof(IdentityResolutionOptions), typeof(IdentityResolutionOptions), errors);
        return new IdentityConfiguration
        {
            Enabled = true, MaxCandidates = options.MaxCandidates, MaxMentionsPerIngestion = options.MaxMentionsPerIngestion, MaxContextUtf8Bytes = options.MaxContextUtf8Bytes,
            MaxAdjudicationsPerIngestion = options.MaxAdjudicationsPerIngestion,
            AdjudicatorMaxOutputTokens = options.AdjudicatorMaxOutputTokens, AdjudicationTimeout = options.AdjudicationTimeout,
            OfferRefusedWriterReferences = options.OfferRefusedWriterReferences,
            DecideStoredFactEnds = options.DecideStoredFactEnds,
            BindStoredFactEnds = options.BindStoredFactEnds,
            ReadUnresolvedMentions = options.ReadUnresolvedMentions,
            PlaceSharedNames = options.PlaceSharedNames,
            KeepMentionsJudgedDifferent = options.KeepMentionsJudgedDifferent,
            RetainDistinctPersonMentions = options.RetainDistinctPersonMentions,
            FileFactsByNameWord = options.FileFactsByNameWord,
            HeldRecordPass = held with { },
            HeldRecordPassTimeout = held.AdjudicationTimeout ?? options.AdjudicationTimeout,
            CopyJoinPass = join with { Types = [.. join.Types ?? []] },
            NewPersonReview = review with { Types = [.. review.Types ?? []] },
            NewPersonReviewTimeout = review.AdjudicationTimeout ?? options.AdjudicationTimeout,
            WholeRecord = whole with { },
            Proof = (options.Proof ?? new IdentityProofOptions()) with { },
            Policies = new ReadOnlyDictionary<string, EntityIdentityPolicy>(policies)
        };
    }

    /// <summary>The reasoning effort a name stands for; null for "omit" or "default" (send none).</summary>
    internal static bool TryEffort(string? name, out Microsoft.Extensions.AI.ReasoningEffort? effort)
    {
        effort = null;
        switch ((name ?? "").Trim().ToLowerInvariant())
        {
            case "" or "omit" or "default": return true;
            case "none": effort = Microsoft.Extensions.AI.ReasoningEffort.None; return true;
            case "low": effort = Microsoft.Extensions.AI.ReasoningEffort.Low; return true;
            case "medium": effort = Microsoft.Extensions.AI.ReasoningEffort.Medium; return true;
            case "high": effort = Microsoft.Extensions.AI.ReasoningEffort.High; return true;
            case "extra-high" or "extrahigh": effort = Microsoft.Extensions.AI.ReasoningEffort.ExtraHigh; return true;
            default: return false;
        }
    }

    private static bool Threshold(double value) => double.IsFinite(value) && value is >= 0 and <= 1;
}
