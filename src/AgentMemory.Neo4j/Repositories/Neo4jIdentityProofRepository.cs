using AgentMemory.Abstractions.Options;
using AgentMemory.Neo4j.Infrastructure;
using AgentMemory.Neo4j.Queries;
using Microsoft.Extensions.Options;
using Neo4j.Driver;

namespace AgentMemory.Neo4j.Repositories;

/// <summary><see cref="IIdentityProofRepository"/> on Neo4j. Needs the <c>identity-evidence</c> extension (migration 0009).</summary>
internal sealed class Neo4jIdentityProofRepository(INeo4jTransactionRunner tx, IOptions<Neo4jOptions> options) : IIdentityProofRepository
{
    // A turn names a handful of people; a bound far above it refuses a runaway caller.
    private const int MaxRowsPerCall = 256;

    public bool IsEnabled => options.Value.Extensions.Contains("identity-evidence");

    private static string Scope(string ownerId) => "owned:" + ownerId;

    public async Task<IReadOnlyList<string>> SaveMentionsAsync(string ownerId, IReadOnlyList<IdentityMentionRecord> mentions, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Bounded(mentions);
        if (!IsEnabled || mentions.Count == 0) return [];
        var scope = Scope(ownerId);
        var ids = new List<string>(mentions.Count);
        var rows = new List<object>(mentions.Count);
        foreach (var mention in mentions)
        {
            ValidateMention(mention);
            var id = IdentityProofIds.Mention(scope, mention.MessageId, mention.QuoteStart, mention.QuoteEnd, mention.SaidCanonical);
            ids.Add(id);
            rows.Add(new Dictionary<string, object?>
            {
                ["id"] = id,
                ["createdAt"] = mention.CreatedAtUtc.ToString("O"),
                ["saidAt"] = mention.SaidAtUtc?.ToString("O"),
                ["decisionId"] = mention.DecisionId,
                ["heldId"] = mention.HeldRecordId,
                ["factEnds"] = mention.FactEnds.Select(end => (object)new Dictionary<string, object?> { ["factId"] = end.FactId, ["role"] = end.Role }).ToArray(),
                ["props"] = new Dictionary<string, object?>
                {
                    ["message_id"] = mention.MessageId, ["session_id"] = mention.SessionId,
                    ["said"] = mention.Said, ["said_canonical"] = mention.SaidCanonical, ["said_form"] = mention.SaidForm,
                    ["quote_start"] = mention.QuoteStart, ["quote_end"] = mention.QuoteEnd, ["said_located"] = mention.SaidLocated,
                    ["written"] = mention.Written, ["written_differs"] = mention.WrittenDiffers, ["speaker_role"] = mention.SpeakerRole,
                    ["descriptor"] = mention.Descriptor, ["descriptor_kind"] = mention.DescriptorKind,
                    ["descriptor_start"] = mention.DescriptorStart, ["descriptor_end"] = mention.DescriptorEnd,
                    ["descriptor_message_id"] = mention.DescriptorMessageId,
                },
            });
        }
        var written = await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityProofQueries.SaveMentions,
                new Dictionary<string, object?> { ["rows"] = rows, ["ownerId"] = ownerId, ["scope"] = scope }).ConfigureAwait(false);
            return (await cursor.SingleAsync().ConfigureAwait(false))["written"].As<long>();
        }, cancellationToken).ConfigureAwait(false);
        return written == mentions.Count ? ids : throw new InvalidOperationException("An identity mention id belongs to another owner.");
    }

    public async Task<IReadOnlyList<IdentityMentionRecord>> ListMentionsAsync(string ownerId, string messageId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Text(messageId);
        if (!IsEnabled) return [];
        return await tx.ReadAsync(async runner =>
        {
            var rows = await (await runner.RunAsync(IdentityProofQueries.MentionsInMessage,
                new Dictionary<string, object?> { ["scope"] = Scope(ownerId), ["messageId"] = messageId }).ConfigureAwait(false)).ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<IdentityMentionRecord>)rows.Select(row =>
            {
                var p = row["node"].As<INode>().Properties;
                return new IdentityMentionRecord
                {
                    Id = Str(p, "id"), MessageId = Str(p, "message_id")!, SessionId = Str(p, "session_id")!, Said = Str(p, "said")!,
                    SaidCanonical = Str(p, "said_canonical")!, SaidForm = Str(p, "said_form")!, QuoteStart = Int(p, "quote_start"), QuoteEnd = Int(p, "quote_end"),
                    SaidLocated = Flag(p, "said_located") ?? false, Written = Str(p, "written")!, WrittenDiffers = Flag(p, "written_differs") ?? false,
                    SpeakerRole = Str(p, "speaker_role")!, Descriptor = Str(p, "descriptor"), DescriptorKind = Str(p, "descriptor_kind"),
                    DescriptorStart = Int(p, "descriptor_start"), DescriptorEnd = Int(p, "descriptor_end"), DescriptorMessageId = Str(p, "descriptor_message_id"),
                    SaidAtUtc = Time(p, "said_at"), CreatedAtUtc = Time(p, "created_at") ?? default,
                    DecisionId = row["decisionId"].As<string?>(), HeldRecordId = row["heldId"].As<string?>(),
                    FactEnds = [.. row["factEnds"].As<List<Dictionary<string, object>>>()
                        .Select(end => new IdentityFactEnd(end["factId"].As<string>(), end["role"].As<string>())).OrderBy(end => end.FactId, StringComparer.Ordinal)
                        .ThenBy(end => end.Role, StringComparer.Ordinal)],
                };
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SaveDecisionProofAsync(string ownerId, string decisionId, int revision, IdentityDecisionProof proof, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Text(decisionId);
        ArgumentNullException.ThrowIfNull(proof);
        ValidateProof(proof, revision);
        if (!IsEnabled) return false;
        return await tx.WriteAsync(runner => WriteDecisionProofAsync(runner, ownerId, decisionId, revision, proof), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The write of <see cref="SaveDecisionProofAsync"/> on a runner the caller already holds, so a decision's record joins the
    /// transaction that wrote the decision (a review's revision, an ingestion's decision).
    /// </summary>
    internal static async Task<bool> WriteDecisionProofAsync(IAsyncQueryRunner runner, string ownerId, string decisionId, int revision, IdentityDecisionProof proof)
    {
        ValidateProof(proof, revision);
        var props = new Dictionary<string, object?>
        {
            ["proof_class"] = proof.ProofClass, ["outcome"] = proof.Outcome, ["proof_basis"] = proof.ProofBasis,
            ["decider_kind"] = proof.DeciderKind, ["decider_name"] = proof.DeciderName, ["authority_rank"] = proof.AuthorityRank,
            ["chosen_entity_id"] = proof.ChosenEntityId, ["chosen_score"] = proof.ChosenScore, ["estimate"] = proof.Estimate, ["margin"] = proof.Margin,
            ["score_profile"] = proof.ScoreProfile, ["widened_to"] = proof.WidenedTo, ["would_change"] = proof.WouldChange.ToArray(),
            ["candidates_truncated"] = proof.CandidatesTruncated, ["said_canonical"] = proof.SaidCanonical,
        };
        var revisionProps = new Dictionary<string, object?>(props) { ["trigger"] = proof.Trigger, ["trigger_ref"] = proof.TriggerRef };
        var cursor = await runner.RunAsync(IdentityProofQueries.SaveDecisionProof, new Dictionary<string, object?>
        {
            ["decisionId"] = decisionId, ["ownerId"] = ownerId, ["scope"] = Scope(ownerId), ["revision"] = revision, ["rank"] = proof.AuthorityRank,
            ["props"] = props, ["revisionProps"] = revisionProps, ["decidedAt"] = proof.DecidedAtUtc.ToString("O"),
        }).ConfigureAwait(false);
        return (await cursor.SingleAsync().ConfigureAwait(false))["written"].As<long>() > 0;
    }

    public async Task<IReadOnlyList<string>> SaveHypothesesAsync(string ownerId, string decisionId, int revision, IReadOnlyList<IdentityHypothesisRecord> hypotheses,
        CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Text(decisionId); Bounded(hypotheses);
        if (revision < 1) throw new ArgumentOutOfRangeException(nameof(revision));
        if (!IsEnabled || hypotheses.Count == 0) return [];
        ValidateHypotheses(hypotheses, decisionId, revision);
        return await tx.WriteAsync(runner => WriteHypothesesAsync(runner, ownerId, decisionId, revision, hypotheses), cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateHypotheses(IReadOnlyList<IdentityHypothesisRecord> hypotheses, string decisionId, int revision)
    {
        foreach (var hypothesis in hypotheses) ValidateHypothesis(hypothesis);
        if (hypotheses.Count(h => h.Kind == "new") != 1) throw new ArgumentException("A revision has exactly one new-person hypothesis.", nameof(hypotheses));
        if (hypotheses.Count(h => h.Chosen) > 1) throw new ArgumentException("A revision has at most one chosen hypothesis.", nameof(hypotheses));
        var ids = hypotheses.Select(h => IdentityProofIds.Hypothesis(decisionId, revision, h.CandidateEntityId)).ToList();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) throw new ArgumentException("A candidate is listed twice.", nameof(hypotheses));
    }

    /// <summary>The write of <see cref="SaveHypothesesAsync"/> on a runner the caller already holds, in the caller's transaction.</summary>
    internal static async Task<IReadOnlyList<string>> WriteHypothesesAsync(IAsyncQueryRunner runner, string ownerId, string decisionId, int revision,
        IReadOnlyList<IdentityHypothesisRecord> hypotheses)
    {
        ValidateHypotheses(hypotheses, decisionId, revision);
        var ids = hypotheses.Select(h => IdentityProofIds.Hypothesis(decisionId, revision, h.CandidateEntityId)).ToList();
        var rows = hypotheses.Select((hypothesis, i) =>
        {
            var props = new Dictionary<string, object?>
            {
                ["decision_id"] = decisionId, ["identity_revision"] = revision, ["kind"] = hypothesis.Kind, ["candidate_entity_id"] = hypothesis.CandidateEntityId,
                ["rank"] = hypothesis.Rank, ["score"] = hypothesis.Score, ["estimate"] = hypothesis.Estimate, ["chosen"] = hypothesis.Chosen,
                ["eligible"] = hypothesis.Eligible, ["ineligible_reason"] = hypothesis.IneligibleReason,
            };
            foreach (var name in IdentityHypothesisRecord.FeatureNames) props[name] = hypothesis.Features.GetValueOrDefault(name);
            return (object)new Dictionary<string, object?>
            { ["id"] = ids[i], ["createdAt"] = hypothesis.CreatedAtUtc.ToString("O"), ["candidateId"] = hypothesis.CandidateEntityId, ["props"] = props };
        }).ToList();
        var cursor = await runner.RunAsync(IdentityProofQueries.SaveHypotheses, new Dictionary<string, object?>
        { ["rows"] = rows, ["ownerId"] = ownerId, ["scope"] = Scope(ownerId), ["decisionId"] = decisionId, ["revision"] = revision }).ConfigureAwait(false);
        var result = await cursor.ToListAsync().ConfigureAwait(false);
        var written = result.Count == 0 ? 0 : result[0]["written"].As<long>();
        return written == 0 ? [] : ids;
    }

    /// <summary>The candidates of one revision, read on a runner the caller already holds (a review reads the revision it replaces).</summary>
    internal static async Task<IReadOnlyList<IdentityHypothesisRecord>> ReadHypothesesAsync(IAsyncQueryRunner runner, string ownerId, string decisionId, int revision)
    {
        var rows = await (await runner.RunAsync(IdentityProofQueries.HypothesesOfRevision, new Dictionary<string, object?>
        { ["scope"] = Scope(ownerId), ["decisionId"] = decisionId, ["revision"] = revision }).ConfigureAwait(false)).ToListAsync().ConfigureAwait(false);
        return rows.Select(row => ToHypothesis(row["node"].As<INode>().Properties)).ToList();
    }

    private static IdentityHypothesisRecord ToHypothesis(IReadOnlyDictionary<string, object> p) => new()
    {
        Id = Str(p, "id"), Kind = Str(p, "kind")!, CandidateEntityId = Str(p, "candidate_entity_id"), Rank = Int(p, "rank") ?? 0,
        Score = Num(p, "score"), Estimate = Num(p, "estimate"), Chosen = Flag(p, "chosen") ?? false, Eligible = Flag(p, "eligible") ?? true,
        IneligibleReason = Str(p, "ineligible_reason"), CreatedAtUtc = Time(p, "created_at") ?? default,
        Features = IdentityHypothesisRecord.FeatureNames.Where(p.ContainsKey).ToDictionary(name => name, name => (object?)p[name], StringComparer.Ordinal),
    };

    public async Task<IReadOnlyList<IdentityHypothesisRecord>> ListHypothesesAsync(string ownerId, string decisionId, int revision, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Text(decisionId);
        if (!IsEnabled) return [];
        return await tx.ReadAsync(async runner =>
        {
            var rows = await (await runner.RunAsync(IdentityProofQueries.HypothesesOfRevision, new Dictionary<string, object?>
            { ["scope"] = Scope(ownerId), ["decisionId"] = decisionId, ["revision"] = revision }).ConfigureAwait(false)).ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<IdentityHypothesisRecord>)rows.Select(row => ToHypothesis(row["node"].As<INode>().Properties)).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> SaveClosurePremisesAsync(string ownerId, IReadOnlyList<ClosurePremiseRecord> premises, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Bounded(premises);
        if (!IsEnabled || premises.Count == 0) return [];
        var scope = Scope(ownerId);
        var ids = new List<string>(premises.Count);
        var rows = new List<object>(premises.Count);
        foreach (var premise in premises)
        {
            ValidatePremise(premise);
            var id = IdentityProofIds.ClosurePremise(scope, premise.ClosedFactId, premise.ClosingFactId);
            ids.Add(id);
            var relied = new List<object>();
            if (premise.ClosedDecisionId is not null)
                relied.Add(new Dictionary<string, object?> { ["side"] = "closed", ["decisionId"] = premise.ClosedDecisionId, ["revision"] = premise.ClosedDecisionRevision });
            if (premise.ClosingDecisionId is not null)
                relied.Add(new Dictionary<string, object?> { ["side"] = "closing", ["decisionId"] = premise.ClosingDecisionId, ["revision"] = premise.ClosingDecisionRevision });
            var props = new Dictionary<string, object?>
            {
                ["closed_fact_id"] = premise.ClosedFactId, ["closing_fact_id"] = premise.ClosingFactId, ["kind"] = premise.Kind, ["state"] = premise.State,
                ["source"] = premise.Source, ["closed_decision_id"] = premise.ClosedDecisionId, ["closed_decision_revision"] = premise.ClosedDecisionRevision,
                ["closing_decision_id"] = premise.ClosingDecisionId, ["closing_decision_revision"] = premise.ClosingDecisionRevision,
                ["closed_class"] = premise.ClosedClass, ["closing_class"] = premise.ClosingClass, ["same_identity"] = premise.SameIdentity,
                ["judge_confidence"] = premise.JudgeConfidence, ["prior_valid_until_precision"] = premise.PriorValidUntilPrecision,
                ["prior_invalidated_reason"] = premise.PriorInvalidatedReason, ["prior_period_key"] = premise.PriorPeriodKey, ["prior_confidence"] = premise.PriorConfidence, ["reopened_by"] = premise.ReopenedBy,
            };
            // F04 REOPEN: written only when a record carries them, so a close's premise is written exactly as before.
            if (premise.ReopenedOperationId is not null) props["reopened_operation_id"] = premise.ReopenedOperationId;
            if (premise.ReopenedNote is not null) props["reopened_note"] = premise.ReopenedNote;
            rows.Add(new Dictionary<string, object?>
            {
                ["id"] = id, ["closedFactId"] = premise.ClosedFactId, ["closingFactId"] = premise.ClosingFactId,
                ["createdAt"] = premise.CreatedAtUtc.ToString("O"), ["priorValidUntil"] = premise.PriorValidUntil?.ToString("O"),
                ["priorRecordedAt"] = premise.PriorValidUntilRecordedAt?.ToString("O"), ["priorInvalidatedAt"] = premise.PriorInvalidatedAt?.ToString("O"),
                ["reopenedAt"] = premise.ReopenedAtUtc?.ToString("O"),
                ["relied"] = relied,
                ["props"] = props,
            });
        }
        var written = await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityProofQueries.SaveClosurePremises,
                new Dictionary<string, object?> { ["rows"] = rows, ["ownerId"] = ownerId, ["scope"] = scope }).ConfigureAwait(false);
            return (await cursor.SingleAsync().ConfigureAwait(false))["written"].As<long>();
        }, cancellationToken).ConfigureAwait(false);
        return written == premises.Count ? ids : [];
    }

    public async Task<IReadOnlyList<ClosurePremiseRecord>> ListClosurePremisesAsync(string ownerId, string closedFactId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Text(closedFactId);
        if (!IsEnabled) return [];
        return await tx.ReadAsync(async runner =>
        {
            var rows = await (await runner.RunAsync(IdentityProofQueries.PremiseOfClosedFact,
                new Dictionary<string, object?> { ["scope"] = Scope(ownerId), ["closedFactId"] = closedFactId }).ConfigureAwait(false)).ToListAsync().ConfigureAwait(false);
            return (IReadOnlyList<ClosurePremiseRecord>)rows.Select(row =>
            {
                var p = row["node"].As<INode>().Properties;
                return new ClosurePremiseRecord
                {
                    Id = Str(p, "id"), ClosedFactId = Str(p, "closed_fact_id")!, ClosingFactId = Str(p, "closing_fact_id")!, Kind = Str(p, "kind")!,
                    State = Str(p, "state")!, Source = Str(p, "source")!, ClosedDecisionId = Str(p, "closed_decision_id"),
                    ClosedDecisionRevision = Int(p, "closed_decision_revision"), ClosingDecisionId = Str(p, "closing_decision_id"),
                    ClosingDecisionRevision = Int(p, "closing_decision_revision"), ClosedClass = Str(p, "closed_class"), ClosingClass = Str(p, "closing_class"),
                    SameIdentity = Str(p, "same_identity")!, JudgeConfidence = Num(p, "judge_confidence"), PriorValidUntil = Time(p, "prior_valid_until"),
                    PriorValidUntilPrecision = Str(p, "prior_valid_until_precision"), PriorValidUntilRecordedAt = Time(p, "prior_valid_until_recorded_at"),
                    PriorInvalidatedReason = Str(p, "prior_invalidated_reason"), PriorPeriodKey = Str(p, "prior_period_key"),
                    PriorInvalidatedAt = Time(p, "prior_invalidated_at"), PriorConfidence = Num(p, "prior_confidence"),
                    CreatedAtUtc = Time(p, "created_at") ?? default, ReopenedAtUtc = Time(p, "reopened_at"), ReopenedBy = Str(p, "reopened_by"),
                    ReopenedOperationId = Str(p, "reopened_operation_id"), ReopenedNote = Str(p, "reopened_note"),
                };
            }).ToList();
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloseContext?> ReadCloseContextAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Text(closedFactId); Text(closingFactId);
        if (!IsEnabled) return null;
        return await tx.ReadAsync(async runner =>
        {
            var rows = await (await runner.RunAsync(IdentityProofQueries.CloseContext, new Dictionary<string, object?>
            { ["ownerId"] = ownerId, ["scope"] = Scope(ownerId), ["closedFactId"] = closedFactId, ["closingFactId"] = closingFactId })
                .ConfigureAwait(false)).ToListAsync().ConfigureAwait(false);
            var closed = rows.Where(row => row["side"].As<string>() == "closed").ToList();
            if (closed.Count == 0 || rows.All(row => row["side"].As<string>() != "closing")) return null;
            static List<SubjectLink> Links(IEnumerable<IRecord> side) =>
                [.. side.Where(row => row["entityId"] is not null).Select(row => new SubjectLink(row["entityId"].As<string>(),
                    row["decisionId"].As<string?>(), row["revision"] is long revision ? (int)revision : null, row["proofClass"].As<string?>()))];
            var first = closed[0];
            static DateTimeOffset? At(object? value) => Neo4jDateTimeHelper.ReadNullableDateTimeOffset(value);
            return new CloseContext
            {
                InvalidatedAt = At(first["invalidatedAt"]), InvalidatedReason = first["invalidatedReason"].As<string?>(),
                PeriodKey = first["periodKey"].As<string?>(), ValidUntil = At(first["validUntil"]),
                ValidUntilPrecision = first["validUntilPrecision"].As<string?>(), ValidUntilRecordedAt = At(first["validUntilRecordedAt"]),
                Confidence = first["confidence"] switch { double d => d, long l => l, _ => null },
                Closed = Links(closed), Closing = Links(rows.Where(row => row["side"].As<string>() == "closing")),
            };
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteClosurePremiseAsync(string ownerId, string closedFactId, string closingFactId, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId); Text(closedFactId); Text(closingFactId);
        if (!IsEnabled) return false;
        var scope = Scope(ownerId);
        return await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityProofQueries.DeleteClosurePremise, new Dictionary<string, object?>
            { ["id"] = IdentityProofIds.ClosurePremise(scope, closedFactId, closingFactId), ["ownerId"] = ownerId, ["scope"] = scope }).ConfigureAwait(false);
            return (await cursor.SingleAsync().ConfigureAwait(false))["deleted"].As<long>() > 0;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> SavePossibleReplacementAsync(string ownerId, PossibleReplacementRecord mark, CancellationToken cancellationToken = default)
    {
        Check(cancellationToken); Owner(ownerId);
        ArgumentNullException.ThrowIfNull(mark);
        Text(mark.ClosedFactId); Text(mark.ClosingFactId); Text(mark.Source);
        In(mark.SameIdentity, IdentityProofCodes.SameIdentity, "same identity");
        if (mark.ClosedClass is not null) In(mark.ClosedClass, IdentityProofCodes.ProofClasses, "closed class");
        if (mark.ClosingClass is not null) In(mark.ClosingClass, IdentityProofCodes.ProofClasses, "closing class");
        if (!IsEnabled) return false;
        return await tx.WriteAsync(async runner =>
        {
            var cursor = await runner.RunAsync(IdentityProofQueries.SavePossibleReplacement, new Dictionary<string, object?>
            {
                ["ownerId"] = ownerId, ["closedFactId"] = mark.ClosedFactId, ["closingFactId"] = mark.ClosingFactId,
                ["createdAt"] = mark.CreatedAtUtc.ToString("O"),
                ["props"] = new Dictionary<string, object?>
                {
                    ["source"] = mark.Source, ["closed_class"] = mark.ClosedClass, ["closing_class"] = mark.ClosingClass,
                    ["same_identity"] = mark.SameIdentity,
                },
            }).ConfigureAwait(false);
            return (await cursor.SingleAsync().ConfigureAwait(false))["written"].As<long>() == 1;
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateMention(IdentityMentionRecord mention)
    {
        ArgumentNullException.ThrowIfNull(mention);
        Text(mention.MessageId); Text(mention.SessionId); Text(mention.Said); Text(mention.SaidCanonical); Text(mention.Written);
        In(mention.SaidForm, IdentityProofCodes.SaidForms, "said form"); In(mention.SpeakerRole, IdentityProofCodes.SpeakerRoles, "speaker role");
        if (mention.SaidLocated)
        {
            // The said form is the characters of the message between the offsets.
            if (mention.QuoteStart is not { } start || mention.QuoteEnd is not { } end || start < 0 || end <= start || end - start != mention.Said.Length)
                throw new ArgumentException("A located mention needs a quote span that is as long as what was said.", nameof(mention));
        }
        else if ((mention.QuoteStart is null) != (mention.QuoteEnd is null) || mention.QuoteStart is < 0 || mention.QuoteEnd < mention.QuoteStart)
            throw new ArgumentException("A quote span needs both offsets, in order.", nameof(mention));
        if ((mention.Descriptor is null) != (mention.DescriptorKind is null))
            throw new ArgumentException("A descriptor and its kind come together.", nameof(mention));
        if (mention.DescriptorKind is not null) In(mention.DescriptorKind, IdentityProofCodes.DescriptorKinds, "descriptor kind");
        foreach (var end in mention.FactEnds) { Text(end.FactId); In(end.Role, IdentityProofCodes.FactEndRoles, "fact end role"); }
    }

    private static void ValidateProof(IdentityDecisionProof proof, int revision)
    {
        if (revision < 1) throw new ArgumentOutOfRangeException(nameof(revision));
        In(proof.ProofClass, IdentityProofCodes.ProofClasses, "proof class"); In(proof.Outcome, IdentityProofCodes.Outcomes, "outcome");
        In(proof.DeciderKind, IdentityProofCodes.DeciderKinds, "decider kind"); Text(proof.ProofBasis); Text(proof.DeciderName);
        if (proof.WidenedTo is not null) In(proof.WidenedTo, IdentityProofCodes.WidenedTo, "widened to");
        if (proof.AuthorityRank is < 1 or > 6) throw new ArgumentOutOfRangeException(nameof(proof), "An authority rank is 1 to 6.");
        // A held decision is open and chooses no identity; an open decision has no link, so it is never "linked". An open decision that
        // today still gets an identity of its own (a pending mention) is recorded as minted, with that identity: the record says what
        // the code did, and the contract check exists to count it.
        if (proof.Outcome == "held" && (proof.ProofClass != "open" || proof.ChosenEntityId is not null) ||
            proof.ProofClass == "open" && proof.Outcome == "linked")
            throw new ArgumentException("A held decision is open and chooses no identity; an open decision is never linked.", nameof(proof));
    }

    private static void ValidateHypothesis(IdentityHypothesisRecord hypothesis)
    {
        ArgumentNullException.ThrowIfNull(hypothesis);
        In(hypothesis.Kind, IdentityProofCodes.HypothesisKinds, "hypothesis kind");
        if ((hypothesis.Kind == "new") != (hypothesis.CandidateEntityId is null))
            throw new ArgumentException("A new-person hypothesis has no candidate, and every other one has.", nameof(hypothesis));
        if (hypothesis.CandidateEntityId is not null) Text(hypothesis.CandidateEntityId);
        if (hypothesis.Chosen && !hypothesis.Eligible) throw new ArgumentException("An ineligible hypothesis cannot be chosen.", nameof(hypothesis));
        var unknown = hypothesis.Features.Keys.FirstOrDefault(name => !IdentityHypothesisRecord.FeatureNames.Contains(name));
        if (unknown is not null) throw new ArgumentException("Unknown evidence feature.", nameof(hypothesis));
    }

    private static void ValidatePremise(ClosurePremiseRecord premise)
    {
        ArgumentNullException.ThrowIfNull(premise);
        Text(premise.ClosedFactId); Text(premise.ClosingFactId); Text(premise.Source);
        In(premise.Kind, IdentityProofCodes.PremiseKinds, "premise kind"); In(premise.State, IdentityProofCodes.PremiseStates, "premise state");
        In(premise.SameIdentity, IdentityProofCodes.SameIdentity, "same identity");
        if (premise.ClosedClass is not null) In(premise.ClosedClass, IdentityProofCodes.ProofClasses, "closed class");
        if (premise.ClosingClass is not null) In(premise.ClosingClass, IdentityProofCodes.ProofClasses, "closing class");
        if (premise.ReopenedNote is not null) In(premise.ReopenedNote, IdentityProofCodes.ReopenNotes, "reopen note");
        if ((premise.ClosedDecisionId is null) != (premise.ClosedDecisionRevision is null) ||
            (premise.ClosingDecisionId is null) != (premise.ClosingDecisionRevision is null))
            throw new ArgumentException("A decision and its revision come together.", nameof(premise));
    }

    private static void Bounded<T>(IReadOnlyList<T> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaxRowsPerCall) throw new ArgumentException("Too many identity proof records for one call.");
    }

    private static void In(string? value, IReadOnlySet<string> codes, string what)
    { if (value is null || !codes.Contains(value)) throw new ArgumentException($"Not a known {what} code."); }

    private static void Owner(string ownerId) => Text(ownerId);
    private static void Check(CancellationToken cancellationToken) => cancellationToken.ThrowIfCancellationRequested();
    private static void Text(string? value)
    { if (string.IsNullOrWhiteSpace(value) || value.Length > 4096) throw new ArgumentException("Identity text must contain 1–4096 characters."); }

    private static string? Str(IReadOnlyDictionary<string, object> p, string name) => p.TryGetValue(name, out var v) ? v as string : null;
    private static int? Int(IReadOnlyDictionary<string, object> p, string name) => p.TryGetValue(name, out var v) && v is long l ? (int)l : null;
    private static double? Num(IReadOnlyDictionary<string, object> p, string name) =>
        p.TryGetValue(name, out var v) ? v switch { double d => d, long l => l, _ => null } : null;
    private static bool? Flag(IReadOnlyDictionary<string, object> p, string name) => p.TryGetValue(name, out var v) && v is bool b ? b : null;
    private static DateTimeOffset? Time(IReadOnlyDictionary<string, object> p, string name) =>
        p.TryGetValue(name, out var v) ? Neo4jDateTimeHelper.ReadNullableDateTimeOffset(v) : null;
}
