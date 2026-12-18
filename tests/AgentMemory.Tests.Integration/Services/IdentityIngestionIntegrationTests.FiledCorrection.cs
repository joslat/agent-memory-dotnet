using System.Text.Json;
using System.Text.RegularExpressions;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Abstractions.Services;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Neo4j.Driver;
using NSubstitute;
using AI = Microsoft.Extensions.AI;

namespace AgentMemory.Tests.Integration.Services;

public sealed partial class IdentityIngestionIntegrationTests
{
    [Theory]
    [InlineData(false, "explicit")]
    [InlineData(true, "explicit")]
    [InlineData(false, "prefix")]
    [InlineData(true, "prefix")]
    [InlineData(false, "declined")]
    [InlineData(true, "declined")]
    [InlineData(false, "bare")]
    [InlineData(true, "bare")]
    [InlineData(false, "different")]
    [InlineData(true, "different")]
    [InlineData(false, "change")]
    [InlineData(true, "change")]
    [InlineData(false, "collision")]
    [InlineData(true, "collision")]
    [InlineData(false, "missing-proof")]
    [InlineData(true, "foreign-proof")]
    [InlineData(false, "disabled")]
    [InlineData(true, "legacy-closure")]
    [InlineData(true, "undated-policy")]
    [InlineData(true, "change-as-correction")]
    [InlineData(false, "correction-as-change")]
    [InlineData(true, "stale-citation")]
    [InlineData(false, "stale-prior-quote")]
    [InlineData(true, "rival")]
    [InlineData(false, "stale-role")]
    [InlineData(true, "foreign-source")]
    [InlineData(true, "judge-failed")]
    [InlineData(false, "reverse")]
    [InlineData(true, "reverse")]
    [InlineData(false, "both-reverse")]
    [InlineData(true, "both-reverse")]
    [InlineData(false, "reverse-off")]
    [InlineData(false, "reverse-unmarked")]
    [InlineData(true, "reverse-wrong")]
    [InlineData(false, "reverse-other")]
    [InlineData(false, "reverse-declined")]
    [InlineData(false, "reverse-foreign")]
    [InlineData(false, "reverse-edit")]
    [InlineData(false, "reverse-revoked")]
    [InlineData(false, "reminder")]
    [InlineData(false, "activity")]
    [InlineData(true, "activity")]
    [InlineData(false, "activity-both")]
    [InlineData(false, "activity-front")]
    [InlineData(false, "activity-disabled")]
    [InlineData(false, "activity-uncertain")]
    [InlineData(false, "activity-declined")]
    [InlineData(false, "activity-unmarked")]
    [InlineData(true, "activity-other")]
    [InlineData(false, "activity-self")]
    [InlineData(false, "activity-change")]
    [InlineData(false, "activity-namesake")]
    [InlineData(false, "activity-missing")]
    [InlineData(false, "activity-rival")]
    [InlineData(false, "activity-foreign")]
    [InlineData(false, "activity-edit")]
    [InlineData(false, "activity-expired")]
    [InlineData(false, "activity-offset")]
    [InlineData(false, "activity-withdrawn")]
    [InlineData(false, "activity-live-company")]
    [InlineData(false, "activity-live-rival")]
    [InlineData(false, "activity-live-role")]
    [InlineData(false, "activity-delayed")]
    [InlineData(false, "activity-same-time")]
    [InlineData(false, "prefix-delayed")]
    [InlineData(false, "scope-label")]
    [InlineData(true, "scope-intent")]
    [InlineData(false, "scope-detail")]
    [InlineData(true, "scope-error")]
    [InlineData(false, "scope-uncertain")]
    [InlineData(true, "scope-denied")]
    [InlineData(false, "scope-new")]
    [InlineData(false, "scope-other")]
    [InlineData(true, "scope-quoted")]
    [InlineData(true, "scope-change")]
    [InlineData(false, "scope-pronoun")]
    [InlineData(false, "scope-report")]
    [InlineData(false, "scope-disabled")]
    [InlineData(true, "scope-relative")]
    [InlineData(false, "scope-intervening")]
    [InlineData(true, "scope-other-session")]
    [InlineData(false, "scope-live-rival")]
    [InlineData(false, "scope-live-company")]
    [InlineData(false, "scope-live-role")]
    [InlineData(true, "scope-live-ordinary")]
    [InlineData(false, "declaration")]
    [InlineData(false, "declaration-revoke")]
    [InlineData(false, "declaration-edit")]
    [InlineData(false, "declaration-declined")]
    [InlineData(false, "declaration-previous")]
    [InlineData(false, "declaration-source")]
    [InlineData(false, "declaration-unrelated")]
    [InlineData(false, "declaration-before")]
    [InlineData(false, "declaration-retired-before")]
    [InlineData(false, "declaration-retired-source")]
    [InlineData(false, "declaration-amend-plain")]
    [InlineData(false, "declaration-amend-front")]
    [InlineData(false, "declaration-amend-declined")]
    [InlineData(false, "declaration-amend-wrong-value")]
    [InlineData(false, "declaration-amend-wrong-role")]
    [InlineData(false, "declaration-amend-different")]
    [InlineData(false, "declaration-amend-extra")]
    [InlineData(false, "declaration-amend-session")]
    [InlineData(false, "declaration-amend-qualified")]
    [InlineData(false, "declaration-amend-uncertain")]
    [InlineData(false, "declaration-amend-change")]
    [InlineData(false, "declaration-amend-off")]
    [InlineData(false, "declaration-amend-disabled")]
    [InlineData(false, "declaration-amend-eager-on")]
    [InlineData(false, "declaration-amend-eager-off")]
    [InlineData(false, "declaration-amend-eager-partial")]
    [InlineData(false, "declaration-amend-topic")]
    [InlineData(false, "declaration-amend-addition")]
    [InlineData(false, "declaration-amend-tie")]
    [InlineData(false, "declaration-amend-after-offset")]
    [InlineData(false, "declaration-amend-after-actor")]
    [InlineData(false, "declaration-amend-after-role")]
    [InlineData(false, "declaration-amend-after-expiry")]
    [InlineData(false, "declaration-amend-after-edge")]
    [InlineData(false, "declaration-amend-altered")]
    [InlineData(false, "declaration-amend-revoked")]
    [InlineData(false, "declaration-amend-foreign")]
    [InlineData(false, "declaration-amend-after-edit")]
    [InlineData(false, "declaration-amend-after-revoke")]
    [InlineData(false, "declaration-amend-after-extra")]
    [InlineData(false, "declaration-amend-after-session")]
    [InlineData(false, "declaration-amend-after-move")]
    [InlineData(false, "declaration-amend-after-rival")]
    [InlineData(false, "declaration-amend-after-delete")]
    [InlineData(false, "declaration-amend-second-revoked")]
    public Task Writer_correction_needs_the_same_person_and_independent_support(bool missing, string mode)
        => CheckWriterCorrection(missing, mode);

    [Theory]
    [InlineData("declaration", "I was wrong about what he repairs.")]
    [InlineData("declaration-previous", "I mixed up what he repairs.")]
    [InlineData("declaration-resumed", "I was mistaken about what he repairs.")]
    [InlineData("declaration-revoke", "I was mistaken about what he repairs.")]
    [InlineData("declaration-declined", "I got what he repairs wrong.")]
    [InlineData("scope-intervening", "I mixed up what he repairs.")]
    [InlineData("scope-other-session", "I mixed up what he repairs.")]
    [InlineData("scope-live-rival", "I got what he repairs wrong.")]
    [InlineData("scope-label", "I was wrong about what he repairs.")]
    [InlineData("scope-other", "I was wrong about what he repairs.")]
    [InlineData("scope-disabled", "I got what he repairs wrong.")]
    [InlineData("scope-uncertain", "Maybe I mixed up what he repairs.")]
    [InlineData("scope-denied", "I was not wrong about what he repairs.")]
    [InlineData("scope-unrelated", "I mixed up what he builds.")]
    [InlineData("scope-addition", "I mixed up what he repairs.")]
    [InlineData("scope-hedge", "I mixed up what he repairs.")]
    [InlineData("scope-pronoun", "I mixed up what he repairs.")]
    [InlineData("scope-new", "I mixed up what he repairs.")]
    public Task Self_correction_separates_the_person_from_the_previous_claim(string mode, string lead)
        => CheckWriterCorrection(false, mode, lead);

    [Theory]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("future")]
    [InlineData("tool")]
    [InlineData("redirect")]
    [InlineData("stacked")]
    [InlineData("after-snapshot")]
    [InlineData("after-shape")]
    [InlineData("fact-only")]
    [InlineData("actor-ref")]
    [InlineData("partial-quote")]
    [InlineData("extra-op")]
    [InlineData("resumed")]
    [InlineData("declined")]
    [InlineData("after-revoke")]
    [InlineData("after-role")]
    [InlineData("after-actor")]
    [InlineData("after-session")]
    [InlineData("after-rival")]
    [InlineData("altered")]
    [InlineData("foreign")]
    [InlineData("revoked")]
    [InlineData("session")]
    [InlineData("tie")]
    [InlineData("extra")]
    [InlineData("wrong-role")]
    [InlineData("wrong-source")]
    [InlineData("change")]
    [InlineData("different")]
    [InlineData("denial")]
    [InlineData("addition")]
    [InlineData("disabled")]
    [InlineData("off")]
    public Task A_correction_about_a_named_relative_needs_the_source_and_earlier_action(string scenario) =>
        CheckWriterCorrection(false, "declaration-directed-" + scenario);

    [Theory]
    [InlineData("declaration", "cite-return")]
    [InlineData("declaration", "cite-edit")]
    [InlineData("declaration", "cite-both")]
    [InlineData("declaration-declined", "cite-both")]
    [InlineData("declaration-edit", "cite-both")]
    [InlineData("declaration-before", "cite-edit")]
    public Task A_stored_actor_reference_must_preserve_independent_role_proof(string mode, string citations) =>
        CheckWriterCorrection(false, mode, strict: true, citations: citations);

    [Theory]
    [InlineData("I might be mixing up two people.", true)]
    [InlineData("I'm unsure which brother this is.", true)]
    [InlineData("Perhaps I have the wrong person.", true)]
    [InlineData("I'm not confident about this. Correction:", true)]
    [InlineData("I am not sure. Correction:", true)]
    [InlineData("I might be mixing up two people.", false)]
    public Task A_writer_reference_cannot_settle_a_disputed_correction(string disclaimer, bool guard) =>
        CheckWriterCorrection(false, "declaration-directed-actor-ref", lead: disclaimer,
            strict: true, variant: guard ? "disputed-ref" : "disputed-off");

    [Theory]
    [InlineData("short")]
    [InlineData("long")]
    [InlineData("wrong-source")]
    [InlineData("wrong-role")]
    [InlineData("addition")]
    [InlineData("denial")]
    [InlineData("different")]
    [InlineData("declined")]
    [InlineData("altered")]
    [InlineData("foreign")]
    [InlineData("future")]
    [InlineData("redirect")]
    [InlineData("after-rival")]
    [InlineData("after-session")]
    [InlineData("after-actor")]
    [InlineData("after-revoke")]
    [InlineData("earlier-addition")]
    [InlineData("earlier-mention")]
    [InlineData("earlier-discussion")]
    [InlineData("same-after-name")]
    public Task A_named_correction_after_a_verified_return_needs_the_same_declaration(string scenario) =>
        CheckWriterCorrection(false, "declaration-directed-" + scenario, verifiedReturn: true);

    [Theory]
    [InlineData("short", 1)]
    [InlineData("short", 3)]
    [InlineData("same-after-name", 2)]
    public Task Rejected_return_uses_the_verified_action_boundary_in_both_chat_sections(string form, int gap) =>
        CheckWriterCorrection(false, "declaration-directed-" + form, verifiedReturn: true, returningGap: gap, checkGate: true);

    [Theory]
    [InlineData("short", 1, 1)]
    [InlineData("short", 2, 1)]
    [InlineData("long", 1, 3)]
    [InlineData("long", 3, 2)]
    [InlineData("wrong-source", 2, 2)]
    [InlineData("wrong-role", 2, 2)]
    [InlineData("declined", 2, 2)]
    [InlineData("altered", 2, 2)]
    [InlineData("foreign", 2, 2)]
    [InlineData("denial", 2, 2)]
    [InlineData("addition", 2, 2)]
    [InlineData("different", 2, 2)]
    [InlineData("after-session", 2, 2)]
    [InlineData("after-reflow", 2, 2)]
    public Task A_spaced_action_keeps_its_original_quote_through_verified_correction(
        string scenario, int returningGap, int correctionGap) =>
        CheckWriterCorrection(false, "declaration-directed-" + scenario, verifiedReturn: true,
            returningGap: returningGap, correctionGap: correctionGap);

    [Theory]
    [InlineData("declaration-amend-uncertain")]
    [InlineData("declaration-amend-wrong-value")]
    [InlineData("declaration-amend-plain")]
    [InlineData("declaration-amend-declined")]
    [InlineData("declaration-amend-altered")]
    public Task Only_a_pending_correction_subject_can_defer_the_update_judge(string mode) =>
        CheckWriterCorrection(false, mode, deferPending: true);

    [Theory]
    [InlineData("plain")]
    [InlineData("front")]
    [InlineData("wrong-value")]
    [InlineData("wrong-role")]
    [InlineData("altered")]
    [InlineData("foreign")]
    [InlineData("declined")]
    [InlineData("revoked")]
    [InlineData("after-edit")]
    [InlineData("after-rival")]
    [InlineData("after-session")]
    [InlineData("after-move")]
    [InlineData("implicit")]
    [InlineData("future")]
    [InlineData("tool")]
    public Task Withdrawal_after_a_named_return_needs_both_people_and_the_exact_old_value(string scenario) =>
        CheckWriterCorrection(false, "declaration-amend-" + scenario, resume: true);

    [Theory]
    [InlineData("future")]
    [InlineData("tool")]
    [InlineData("after-late-start")]
    [InlineData("after-snapshot")]
    public Task Withdrawal_naming_the_old_object_still_needs_a_current_user_assertion(string scenario) =>
        CheckWriterCorrection(false, "declaration-amend-" + scenario);

    [Theory]
    [InlineData(true, "front")]
    [InlineData(false, "plain")]
    public Task Omitted_people_in_a_declaration_can_support_a_return_and_correction(bool alternate, string form) =>
        CheckWriterCorrection(alternate, "declaration-amend-" + form, resume: true, recoverDeclaration: true);

    [Theory]
    [InlineData(false, "explicit")]
    [InlineData(true, "explicit")]
    [InlineData(false, "prefix")]
    [InlineData(false, "strict-prefix-intervening")]
    [InlineData(true, "strict-prefix-other-session")]
    [InlineData(true, "scope-label")]
    [InlineData(false, "change")]
    [InlineData(true, "declined")]
    [InlineData(false, "without-judge")]
    [InlineData(false, "declaration-amend-plain")]
    [InlineData(false, "declaration-directed-short")]
    [InlineData(false, "additional")]
    [InlineData(true, "additional")]
    [InlineData(false, "declaration-additional")]
    [InlineData(false, "additional-revoke")]
    [InlineData(false, "additional-revoke-current")]
    [InlineData(false, "additional-settings")]
    [InlineData(false, "additional-no-actor")]
    [InlineData(false, "additional-retire")]
    [InlineData(false, "additional-deleted")]
    [InlineData(false, "additional-deleted-no-actor")]
    [InlineData(false, "additional-deleted-no-actor-disabled")]
    [InlineData(false, "additional-import")]
    [InlineData(false, "additional-unindexed")]
    [InlineData(false, "additional-conflicting-root")]
    [InlineData(false, "additional-overlap")]
    [InlineData(false, "additional-collision")]
    [InlineData(false, "additional-altered")]
    [InlineData(false, "additional-foreign")]
    [InlineData(false, "additional-mixed")]
    [InlineData(false, "addition-disabled")]
    [InlineData(false, "addition-disputed")]
    [InlineData(false, "addition-redirect")]
    [InlineData(false, "addition-foreign")]
    [InlineData(false, "addition-intervening")]
    public Task Strict_subject_correction_keeps_a_second_activity_without_a_withdrawal(bool alternate, string mode) =>
        CheckWriterCorrection(alternate, mode, strict: mode != "addition-disabled");

    [Theory]
    [InlineData("prefix")]
    [InlineData("declaration")]
    [InlineData("declaration-declined")]
    [InlineData("strict-prefix-intervening")]
    [InlineData("strict-prefix-other-session")]
    [InlineData("stale-prior-quote")]
    [InlineData("stale-role")]
    [InlineData("foreign-source")]
    [InlineData("explicit")]
    [InlineData("declined")]
    [InlineData("prefix", "missing-source")]
    [InlineData("prefix", "extra")]
    [InlineData("prefix", "future")]
    [InlineData("prefix", "stale-winner")]
    [InlineData("declined", "retry-deleted")]
    [InlineData("prefix", "redirect")]
    public Task Explicit_correction_of_an_embedded_activity_needs_both_statements(string mode, string? variant = null) =>
        CheckWriterCorrection(false, mode, strict: true, embedded: true, variant: variant);

    private async Task CheckWriterCorrection(bool missing, string mode, string? lead = null, bool deferPending = false,
        bool resume = false, bool recoverDeclaration = false, bool strict = false, bool verifiedReturn = false,
        bool embedded = false, string? variant = null, int returningGap = 1, int correctionGap = 1, bool checkGate = false,
        string? citations = null)
    {
        bool citeReturn = citations is "cite-return" or "cite-both";
        bool citeEdit = citations is "cite-edit" or "cite-both";
        bool alternate = missing || resume && mode == "declaration-amend-front";
        string source = alternate ? "Lena Gray" : "Evan Lee";
        string actor = alternate ? "Leon Dale" : "Sam Cole";
        string role = alternate ? "nephew" : "brother";
        bool activity = mode.StartsWith("activity", StringComparison.Ordinal);
        bool declaration = mode.StartsWith("declaration", StringComparison.Ordinal);
        bool additional = mode.StartsWith("additional", StringComparison.Ordinal) || mode == "declaration-additional";
        bool amend = mode.StartsWith("declaration-amend-", StringComparison.Ordinal);
        bool directed = mode.StartsWith("declaration-directed-", StringComparison.Ordinal);
        var amendment = amend ? mode["declaration-amend-".Length..] : directed ? mode["declaration-directed-".Length..] : "";
        string first = missing ? $"{actor}, the {role} of {source}, draws portraits." :
            $"{source}'s {role} {actor} draws portraits.";
        if (missing && activity) first = $"The {role} of {source} is {actor}, who draws portraits.";
        if (declaration) first = $"{actor} is {source}'s {role}.";
        string inverse = $"{actor}, whose {(missing ? "aunt" : "brother")} is {source},";
        string priorName = mode switch
        {
            "declaration-directed-earlier-addition" => $"That same {role}, {actor}, also",
            "declaration-directed-earlier-mention" => $"The {role} I mentioned, {actor},",
            "declaration-directed-earlier-discussion" => $"{actor}, the {role} we discussed,",
            "declaration-directed-same-after-name" => $"{actor}, the same {role},",
            _ when verifiedReturn => $"That same {role}, {actor},",
            "declaration-amend-implicit" => $"That same {role}, {actor},",
            _ when resume && alternate => $"That was {source}'s {role} I just mentioned. {actor}",
            _ when resume => $"Returning to {source}'s {role}. {actor}",
            "declaration-previous" => $"That same {role}, {actor},",
            "declaration-resumed" => $"Returning to {source}'s {role}. {actor}",
            "declaration-directed-resumed" => $"That was {source}'s {role} I just mentioned. {actor}",
            "both-reverse" => inverse,
            "activity-both" => $"{actor}, who draws portraits,",
            "reminder" => $"Remember {actor}, who draws portraits? {actor}",
            _ => $"{actor}, {source}'s {role},"
        };
        string later = embedded ? $"{actor}, who repairs radios, is the {role} of {source}." :
            $"{priorName} repairs{new string(' ', returningGap)}radios.";
        string identification = missing ? $"{source}'s {role} {actor}" : $"{actor}, the {role} of {source},";
        string correction = mode switch
        {
            "declaration-amend-front" => $"I was wrong about the radios. That same {role}, {actor}, repairs lamps.",
            "declaration-amend-topic" => $"Scratch the radios. About that {role}: {actor} repairs lamps.",
            "declaration-amend-addition" => $"Keep the radios. {actor}, the {role} I mentioned, repairs lamps.",
            "declaration-amend-wrong-value" => $"Scratch the boats. {actor}, the {role} I mentioned, repairs lamps.",
            "declaration-amend-wrong-role" => $"Scratch the radios. {actor}, the cousin I mentioned, repairs lamps.",
            "declaration-amend-uncertain" => $"Maybe scratch the radios. {actor}, the {role} I mentioned, repairs lamps.",
            "declaration-amend-qualified" => $"Scratch the radios. {actor}, the {role} I mentioned, also repairs lamps.",
            "declaration-amend-different" => $"Scratch the radios. Another {actor}, the {role} I mentioned, repairs lamps.",
            _ when amend => $"Scratch the radios. {actor}, the {role} I mentioned, repairs lamps.",
            "scope-live-ordinary" => $"Correction: {identification} repairs lamps.",
            "addition-disputed" => $"Correction: {identification} also repairs lamps.",
            _ when additional || mode.StartsWith("addition-", StringComparison.Ordinal) => $"{identification} also repairs lamps.",
            _ when declaration => $"One correction. {identification} repairs lamps.",
            _ when mode.StartsWith("scope-live-", StringComparison.Ordinal) => $"One correction. {identification} repairs lamps.",
            "scope-label" => $"A small correction. {identification} repairs lamps.",
            "scope-intent" => $"To correct my previous statement, {identification} repairs lamps.",
            "scope-detail" => $"My previous statement needs a correction. {identification} repairs lamps.",
            "scope-error" or "scope-intervening" or "scope-other-session" => $"I got the last detail wrong. {identification} repairs lamps.",
            "scope-uncertain" => $"Maybe a correction. {identification} repairs lamps.",
            "scope-denied" => $"No correction. {identification} repairs lamps.",
            "scope-new" => $"Small correction. Another {actor}, the {role} of {source}, repairs lamps.",
            "scope-other" => $"Small correction. {actor}, Ivy Hart's {role}, repairs lamps.",
            "scope-quoted" => $"A correction. “{identification} repairs lamps.”",
            "scope-change" or "scope-disabled" => $"A correction. {identification} repairs lamps.",
            "scope-pronoun" => $"A correction about {source}'s {role} {actor}. He repairs lamps.",
            "scope-report" => $"A correction. Sara Lane said {identification} repairs lamps.",
            "scope-relative" => $"A correction. {source}'s {role} {actor} also repairs lamps.",
            "activity-front" => $"Correction: The person who draws portraits, {actor}, repairs lamps.",
            "activity-other" => $"Correction: {actor}, who draws landscapes, repairs lamps.",
            "activity-uncertain" => $"Correction: {actor}, who draws portraits, also repairs lamps.",
            "activity-unmarked" => $"{actor}, who draws portraits, repairs lamps.",
            "activity-self" => $"Correction: {actor}, who repairs radios, repairs lamps.",
            "activity-namesake" => $"Correction: Another {actor}, who draws portraits, repairs lamps.",
            _ when activity => $"Correction: {actor}, who draws portraits, repairs lamps.",
            "reverse-wrong" => $"Correction: {actor}, whose daughter is {source}, repairs lamps.",
            "reverse-other" => $"Correction: {actor}, whose brother is Abel Cross, repairs lamps.",
            "reverse-unmarked" => $"{inverse} repairs lamps.",
            _ when mode.Contains("reverse", StringComparison.Ordinal) => $"Correction: {inverse} repairs lamps.",
            "bare" => $"{actor} repairs lamps.",
            "different" => $"{actor}, Ivy Hart's {role}, repairs lamps.",
            "strict-prefix-intervening" or "strict-prefix-other-session" => $"Correction: {identification} repairs lamps.",
            "prefix" or "prefix-delayed" or "correction-as-change" or "reminder" => $"Correction: {identification} repairs lamps.",
            "change" or "change-as-correction" => $"{identification} now repairs lamps.",
            _ => $"{identification} repairs lamps."
        };
        if (embedded && mode != "explicit") correction = $"Correction: {identification} repairs lamps.";
        string replacement = mode switch
        {
            "scope-addition" => "lamps too",
            "scope-hedge" => "lamps perhaps",
            _ => "lamps"
        };
        if (lead is not null)
            correction = mode switch
            {
                "scope-pronoun" => $"{lead} As for {actor}, he repairs lamps.",
                "scope-new" => $"{lead} Another {identification} repairs lamps.",
                "scope-other" => $"{lead} {actor}, Ivy Hart's {role}, repairs lamps.",
                _ => $"{lead} {identification} repairs {replacement}."
            };
        if (directed)
        {
            string description = amendment switch
            {
                "wrong-role" => $"{source}'s cousin",
                "wrong-source" => $"Ivy Hart's {role}",
                _ => $"{source}’s {role}"
            };
            string assertion = amendment switch
            {
                "addition" => $"{actor} also repairs lamps.",
                "denial" => $"{actor} never repairs lamps.",
                "different" => $"A different {actor} repairs lamps.",
                _ => $"{actor} repairs lamps."
            };
            correction = amendment == "short" ? $"Correction about {description}. {assertion}" :
                $"Let me correct what I said about {description}. {assertion}";
            correction = correction.Replace("repairs lamps.", $"repairs{new string(' ', correctionGap)}lamps.",
                StringComparison.Ordinal);
            if (variant is "disputed-ref" or "disputed-off")
                correction = $"{lead} {actor} repairs lamps.";
        }
        bool isCorrection = amendment != "change" && mode is not ("change" or "correction-as-change" or "activity-change" or "scope-change");
        bool shouldJoin = directed ? amendment is "short" or "long" or "resumed" or "declined" or "altered" or "foreign" or "stacked" or "same-after-name" ||
            amendment.StartsWith("after-", StringComparison.Ordinal) :
            amend ? amendment is "plain" or "front" or "declined" or "altered" or "foreign" ||
            amendment.StartsWith("after-", StringComparison.Ordinal) :
            declaration || additional || mode is "explicit" or "prefix" or "declined" or "change" or "judge-failed" or
            "reverse" or "both-reverse" or "reverse-revoked" or "reverse-declined" or "reminder" or
            "activity" or "activity-front" or "activity-both" or "activity-declined" or "activity-withdrawn" or
            "activity-live-company" or "activity-live-rival" or "activity-live-role" or
            "activity-delayed" or "activity-same-time" or "prefix-delayed" or
            "scope-label" or "scope-intent" or "scope-detail" or "scope-error" or "scope-intervening" or "scope-other-session" or
            "scope-live-role" or "scope-live-rival" or "scope-live-company" or "scope-live-ordinary";
        bool shouldClose = shouldJoin && amendment != "declined" && mode is not ("declaration-declined" or "declined" or "judge-failed" or "reverse-declined" or "activity-declined" or
            "activity-delayed" or "activity-same-time" or "prefix-delayed" or "scope-intervening" or "scope-other-session");
        await SaveInitialMessages(first, later);
        await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
            MATCH (c:Conversation {id:'conversation'}), (a:Message {id:'turn-1'}), (b:Message {id:'turn-2'})
            SET c.session_id='scenario', a.embedding=[1.0,0.0,0.0,0.0], b.embedding=[1.0,0.0,0.0,0.0]
            WITH c WHERE NOT $beforeEdit
            CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-3', role:'user', content:$text,
                conversation_id:c.id, session_id:c.session_id, timestamp:datetime(), embedding:[1.0,0.0,0.0,0.0]})
            """, new { text = correction, beforeEdit = checkGate }));
        if (mode is "scope-intervening" or "strict-prefix-intervening" or "addition-intervening" || amendment == "extra")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'}), (b:Message {id:'turn-2'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'other', role:'user', content:'One more point.',
                    conversation_id:c.id, session_id:c.session_id, timestamp:b.timestamp+duration('PT5S')})
                """));
        if (mode is "scope-other-session" or "strict-prefix-other-session" || amendment == "session")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (b:Message {id:'turn-2'}) SET b.session_id='another-session'
                """));
        if (mode is "activity-delayed" or "activity-same-time" or "prefix-delayed" || amendment == "tie")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (b:Message {id:'turn-2'}), (c:Message {id:'turn-3'})
                SET c.timestamp=b.timestamp-duration({seconds:$seconds})
                """, new { seconds = mode == "activity-same-time" || amendment == "tie" ? 0 : 20 }));
        List<object> intro = [];
        if (!missing && !recoverDeclaration) intro.AddRange([ObserveName(source), ObserveName(actor)]);
        intro.Add(ObserveFact($"{source} | {role} | {actor}", first));
        if (!declaration) intro.Add(ObserveFact($"{actor} | draws | portraits", first));
        string intervening = $"{actor}, the {role} of {source}, also repairs watches.";
        static AI.ChatResponse Reply(object[] ops) =>
            new(new AI.ChatMessage(AI.ChatRole.Assistant, JsonSerializer.Serialize(new { ops })));
        bool offered = false;
        int calls = 0;
        var client = Substitute.For<AI.IChatClient>();
        client.GetResponseAsync(Arg.Any<IEnumerable<AI.ChatMessage>>(), Arg.Any<AI.ChatOptions?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                string context = call.Arg<IEnumerable<AI.ChatMessage>>().Last(m => m.Role == AI.ChatRole.User).Text;
                if (!context.Contains("STORED (live, most relevant):")) return Reply([]);
                if (++calls == 1) return Reply([.. intro]);
                object CiteActor()
                {
                    var labels = Regex.Matches(context, @"(?m)^(E[0-9]+): " + Regex.Escape(actor) + @" \(PERSON\)");
                    return new
                    {
                        op = "add", kind = "entity", text = actor + " (PERSON)", quote = actor,
                        @ref = labels.Cast<Match>().Single().Groups[1].Value
                    };
                }
                if (calls == 2) return Reply([citeReturn ? CiteActor() : ObserveName(actor),
                    ObserveFact($"{actor} | repairs | radios", later)]);
                if (variant == "redirect" && calls == 3)
                    return Reply([ObserveName(actor), ObserveFact($"{actor} | repairs | watches", intervening)]);
                var match = Regex.Match(context, @"(?m)^(F[0-9]+): " + Regex.Escape($"{actor} | repairs | radios"));
                offered = match.Success;
                var operation = new
                {
                    op = offered ? (isCorrection ? "correct" : "replace") : "add",
                    id = offered ? match.Groups[1].Value : null,
                    kind = "fact", text = $"{actor} | repairs | {replacement}",
                    quote = amendment switch
                    {
                        "partial-quote" => $"{actor} repairs lamps.",
                        "eager-partial" => correction["Scratch the radios. ".Length..],
                        _ => correction
                    }
                };
                return amendment switch
                {
                    "fact-only" => Reply([operation]),
                    "actor-ref" => Reply([new
                    {
                        op = "add", kind = "entity", text = actor + " (PERSON)", quote = actor,
                        @ref = Regex.Match(context, @"(?m)^(E[0-9]+): " + Regex.Escape(actor) + @"\b").Groups[1].Value
                    }, operation]),
                    "extra-op" => Reply([ObserveName(actor), operation, ObserveName("Absent Person")]),
                    _ => Reply([citeEdit ? CiteActor() : ObserveName(actor), operation])
                };
            });
        var vectors = Substitute.For<IEmbeddingOrchestrator>();
        vectors.EmbedAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            additional && call.Arg<string>().Contains("portraits", StringComparison.Ordinal) ? new float[] { 0, 0, 1, 0 } :
            additional && call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0.6f, 0.8f, 0, 0 } :
            call.Arg<string>().StartsWith(actor, StringComparison.Ordinal) ? new float[] { 0, 1, 0, 0 } : [1, 0, 0, 0]);
#pragma warning disable AMGATE001
        var judge = Substitute.For<IMemoryUpdateJudge>();
        int judgements = 0;
        var proposedPairs = new List<MemoryUpdatePair>();
        bool interposed = false;
        judge.IsEnabled.Returns(mode != "without-judge");
        judge.JudgeAsync(Arg.Any<MemoryUpdateRequest>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                judgements++;
                proposedPairs.AddRange(call.Arg<MemoryUpdateRequest>().Pairs);
                if (mode == "judge-failed") throw new InvalidOperationException("Judge unavailable.");
                string? edit = mode switch
                {
                    "stale-citation" => "MATCH (f:Fact {object:'lamps'}) SET f.metadata='{}'",
                    "stale-prior-quote" => "MATCH (f:Fact {object:'radios'}) SET f.metadata='{}'",
                    "stale-role" or "activity-edit" or "declaration-edit" => "MATCH (m:Message {id:'turn-1'}) SET m.content='Withdrawn.'",
                    "activity-offset" => "MATCH (f:Fact {object:'portraits'}) SET f.metadata='{}'",
                    "activity-expired" => "MATCH (f:Fact {object:'portraits'}) SET f.valid_until=datetime('2025-01-01T00:00:00Z')",
                    "declaration-amend-altered" or "declaration-directed-altered" => "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'",
                    "declaration-directed-stacked" => """
                        MATCH (m:Message {id:'turn-3'})<-[:EXTRACTED_FROM]-(f:Fact)
                        CREATE (:Fact {id:'extra',owner_id:f.owner_id,subject:'unrelated',predicate:'plays',
                            object:'tennis',source_message_ids:[m.id]})-[:EXTRACTED_FROM]->(m)
                        """,
                    "declaration-amend-foreign" or "declaration-directed-foreign" => """
                        MATCH (m:Message {id:'turn-2'})
                        CREATE (:Conversation {id:'foreign',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                        """,
                    "reverse-edit" => "MATCH (m:Message {id:'turn-3'}) SET m.content='Withdrawn.'",
                    "foreign-source" or "reverse-foreign" or "activity-foreign" => """
                        MATCH (m:Message {id:'turn-3'})
                        CREATE (:Conversation {id:'foreign',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                        """,
                    _ => null
                };
                if (edit is not null)
                {
                    await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(edit));
                    interposed = true;
                }
                return (IReadOnlyDictionary<string, double>)call.Arg<MemoryUpdateRequest>().Pairs
                    .ToDictionary(p => p.Key, _ => variant == "retry-deleted" && judgements > 1 ? 1d :
                        amendment == "declined" || mode is "declined" or "reverse-declined" or "activity-declined" or "declaration-declined" ? 0d : 1d);
            });
        ServiceProvider Start(IIdentityAdjudicator? model = null, bool disableReplacements = false) =>
            Host(conversationalPolicies: true, writerClient: client, fullNameMentions: true,
                vectors: vectors, adjudicator: model, configure: services =>
            {
                services.AddSingleton(judge);
                services.Configure<MemoryOptions>(o =>
                {
                    o.Extraction.RequireSameSubjectForWriterReplacements = mode != "legacy-closure" && !disableReplacements;
                    o.Extraction.DeferCorrectionsForPendingSubjects = deferPending;
                    o.Extraction.RequireExplicitSubjectCorrections = strict && !disableReplacements;
                    o.Extraction.QualifyWriterReplacementsByRole = !disableReplacements && amendment is not ("disabled" or "eager-off") &&
                        mode is not ("disabled" or "activity-disabled" or "scope-disabled");
                    o.Extraction.BitemporalChanges = mode != "undated-policy";
                });
                services.Configure<IdentityResolutionOptions>(o =>
                {
                    o.ConfirmPeopleByPriorFact = true;
                    o.ConfirmPeopleByRelativeClause = embedded;
                    o.ConfirmPeopleByFamilyDeclaration = declaration;
                    o.ConfirmPeopleByPreviousRole = mode is "declaration-previous" or "declaration-resumed" ||
                    (amend || directed) && amendment != "off";
                    if (directed || citeReturn || citeEdit) o.DeferUncertainPersonReferences = variant != "disputed-off";
                    o.ConfirmPeopleByReciprocalRole = mode.Contains("reverse", StringComparison.Ordinal) && mode != "reverse-off";
                    o.ObserveQuotedFamilyIntroductions = true;
                    o.ObserveQuotedFamilyDeclarations = recoverDeclaration;
                });
            });
#pragma warning restore AMGATE001
        await using var host = Start();
        await using var write = host.CreateAsyncScope();
        var services = write.ServiceProvider;
        var store = services.GetRequiredService<IFactRepository>();
        var stage = services.GetRequiredService<IExtractionStage>();
        var save = services.GetRequiredService<IPersistenceStage>();
        Task<ExtractionStageResult> Read(int n, string text) => stage.ExtractAsync([InitialTurn(text) with
        {
            MessageId = $"turn-{n}", TimestampUtc = DateTimeOffset.UtcNow.AddMinutes(n == 4 ? -0.5 : n - 3)
        }], ExtractionTypes.All, Scope);
        await save.PersistAsync(await Read(1, first), Scope.OwnerId);
        var id = (await store.GetPersonIdentitiesAsync(100, Scope)).Single(p => p.Surfaces.Contains(actor)).EntityId;
        var relationship = (await store.FindByTripleAsync(source, role, actor, Scope))!;
        // The retry must not redirect a correction to either kind of initial evidence.
        var original = declaration ? relationship : (await store.FindByTripleAsync(actor, "draws", "portraits", Scope))!;
        var second = await Read(2, later);
        async Task CheckCitedReplay(ExtractionStageResult turn)
        {
            var person = turn.RawEntities[0];
            var other = turn.RawEntities[1];
            var pointer = person.Reference!;
            foreach (var altered in new[]
            {
                turn with { RawEntities = [person with { Reference = pointer with { EntityId = other.Reference!.EntityId } }, other] },
                turn with { RawEntities = [person with { Reference = pointer with { Quote = source } }, other] },
                turn with { RawEntities = [person with { Reference = pointer with { Implied = true } }, other] },
                turn with { RawEntities = [person with { Reference = null }, other] },
                turn with { RawEntities = [person, other with { Reference = other.Reference! with { EntityId = id } }] },
                turn with { RawEntities = [] }
            })
            {
                Func<Task> redirected = () => save.PersistAsync(altered, Scope.OwnerId);
                await redirected.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            }
        }
        if (citeReturn)
            second.RawEntities.Should().ContainSingle(e => e.Name == actor && e.Reference != null &&
                e.Reference.EntityId == id && e.Reference.Quote == actor && !e.Reference.Implied);
        await save.PersistAsync(second, Scope.OwnerId);
        if (citeReturn)
        {
            var again = await save.PersistAsync(second, Scope.OwnerId);
            again.Outcomes.Where(o => o.Stage == IngestionStage.Persistence)
                .Should().OnlyContain(o => o.Effect == MemoryWriteEffect.AlreadyStored && o.Closed.Count == 0);
            await CheckCitedReplay(second);
        }
        var prior = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
        (await store.GetPersonDetailsAsync([id], [], 8, Scope)).Should().Contain(f => f.FactId == prior.FactId);
        if (checkGate)
        {
            await CheckReturnVote(source, role, priorName, first, later);
            return;
        }
        if (variant == "redirect")
        {
            // A valid second assertion about this actor intervenes. The writer still points to the older one.
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (c:Conversation {id:'conversation'}), (b:Message {id:'turn-2'})
                CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'turn-4', role:'user', content:$text,
                    conversation_id:c.id, session_id:c.session_id, timestamp:b.timestamp+duration('PT5S')})
                """, new { text = intervening }));
            await save.PersistAsync(await Read(4, intervening), Scope.OwnerId);
            var middle = (await store.FindByTripleAsync(actor, "repairs", "watches", Scope))!;
            (await store.GetPersonDetailsAsync([id], [], 8, Scope)).Should().Contain(f => f.FactId == middle.FactId);
        }
        if (amendment.StartsWith("eager-", StringComparison.Ordinal))
        {
            // A partial writer quote cannot qualify for the three-statement
            // check. Leave the existing adjudication path available.
            int requests = 0;
            var model = Substitute.For<IIdentityAdjudicator>();
            model.GetDecisionAsync(Arg.Any<IdentityAdjudicationRequest>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                requests++;
                return "{\"decision\":\"uncertain\",\"evidence\":[]}";
            });
            await using var contextual = Start(model);
            await using var run = contextual.CreateAsyncScope();
            stage = run.ServiceProvider.GetRequiredService<IExtractionStage>();
            var planned = await Read(3, correction);
            var operation = planned.FilteredFacts.Should().ContainSingle().Which;
            operation.ReplacesId.Should().Be(prior.FactId);
            (operation.SourceQuoteStart, requests).Should().Be((
                amendment == "eager-partial" ? "Scratch the radios. ".Length : 0, amendment == "eager-on" ? 0 : 1));
            if (amendment != "eager-on")
            {
                await run.ServiceProvider.GetRequiredService<IPersistenceStage>().PersistAsync(planned, Scope.OwnerId);
                (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
            }
            return;
        }
        var third = await Read(3, correction);
        third.WriterFallbackReason.Should().BeNull();
        if (citeEdit)
            third.RawEntities.Should().ContainSingle(e => e.Name == actor && e.Reference != null &&
                e.Reference.EntityId == id && e.Reference.Quote == actor && !e.Reference.Implied);
        var proposal = third.FilteredFacts.Should().ContainSingle().Which;
        calls.Should().Be(variant == "redirect" ? 4 : 3);
        offered.Should().BeTrue();
        proposal.ReplacesId.Should().Be(prior.FactId);
        proposal.ReplacementIsCorrection.Should().Be(isCorrection);
        if (variant is "disputed-ref" or "disputed-off")
        {
            third.RawEntities.Should().ContainSingle(e => e.Name == actor && e.Reference != null &&
                e.Reference.EntityId == id && e.Reference.Quote == actor);
            var decision = third.IdentityPlans.Single(p => p.Decision.Observation.Name == actor).Decision;
            var disputedResult = await save.PersistAsync(third, Scope.OwnerId);
            disputedResult.Outcomes.SelectMany(o => o.Closed).Should().BeEmpty();
            (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
            var disputed = await store.FindByTripleAsync(actor, "repairs", "lamps", Scope);
            disputed.Should().NotBeNull();
            var details = await store.GetPersonDetailsAsync([id], [], 8, Scope);
            details.Should().Contain(f => f.FactId == prior.FactId);
            var disputedArchive = services.GetRequiredService<IMessageRepository>();
            (await disputedArchive.GetByIdAsync("turn-3"))!.Content.Should().Be(correction);
            decision.Status.Should().Be(variant == "disputed-ref" ? IdentityDecisionKind.Pending : IdentityDecisionKind.Confirmed);
            details.Any(f => f.FactId == disputed!.FactId).Should().Be(variant == "disputed-off");
            return;
        }
        if (amendment is "fact-only" or "actor-ref" or "partial-quote" or "extra-op")
        {
            if (amendment == "actor-ref")
                third.RawEntities.Should().Contain(e => e.Name == actor && e.Reference != null && !e.Reference.Implied);
            var refused = await save.PersistAsync(third, Scope.OwnerId);
            judgements.Should().Be(0);
            refused.Outcomes.SelectMany(o => o.Closed).Should().BeEmpty();
            (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
            return;
        }
        var person = third.IdentityPlans.Single(p => p.Decision.Observation.Name == actor).Decision;
        if (mode == "addition-redirect")
        {
            var other = proposal with { ReplacesId = original.FactId };
            third = third with { RawFacts = [other], FilteredFacts = [other] };
        }
        if (mode == "additional-overlap")
        {
            // Neither another owner nor a detached revision is a receipt for this turn.
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (d:IdentityDecision {id:'outside', owner_id:'other', owner_scope:'owned:other'})
                  -[:HAS_IDENTITY_REVISION]->(:IdentityDecisionRevision {id:'outside-v1', owner_id:'other',
                      owner_scope:'owned:other', identity_revision:1, identity_reassertion_root_id:'turn-3',
                      identity_record_json:'IdentityOnlyAddition'})
                CREATE (:IdentityDecisionRevision {id:'orphan', owner_id:$owner, owner_scope:$scope,
                      identity_revision:1, identity_reassertion_root_id:'turn-3', identity_record_json:'IdentityOnlyAddition'})
                """, new { owner = Scope.OwnerId, scope = "owned:" + Scope.OwnerId }));
        }
        if (mode == "addition-foreign")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'})
                CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                """));
        if (mode is "collision" or "additional-collision")
        {
            var other = await store.UpsertAsync(new Fact
            {
                FactId = "other", OwnerId = Scope.OwnerId, Subject = actor, Predicate = "repairs",
                Object = "lamps", Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow
            });
            Func<Task> collision = () => save.PersistAsync(third, Scope.OwnerId);
            await collision.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            (await store.GetByIdAsync(other.FactId))!.SourceMessageIds.Should().Equal("source");
            (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
            (await StoredDecisions()).Should().NotContain(d => d.DecisionId == person.DecisionId);
            return;
        }
        if (mode is "missing-proof" or "activity-missing") (await store.InvalidateAsync(original.FactId, Scope)).Should().BeTrue();
        if (mode is "rival" or "activity-rival")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                CREATE (:Entity {id:'rival',owner_id:$owner,type:'PERSON',name:$actor,
                    canonical_name:$actor,created_at:datetime(),confidence:1.0})
                """, new { owner = Scope.OwnerId, actor }));
        if (mode == "foreign-proof")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-1'})
                CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)
                """));
        async Task RevokeSource(ExtractionStageResult result)
        {
            var reference = result.IdentityPlans.Single(p => p.Decision.Observation.Name == source).Decision;
            await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
            {
                DecisionId = reference.DecisionId, OperationId = "withdraw-later-source", ExpectedVersion = reference.Version,
                Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "A later reference changed."
            }, Scope.OwnerId);
            if (mode != "declaration-before" && amendment != "revoked") await RetireReferenceObservation(reference);
        }
        if (mode is "declaration-before" or "declaration-retired-before" || amendment is "revoked" or "second-revoked")
            await RevokeSource(second);
        if (amendment == "future")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (f:Fact {object:'radios'}) SET f.valid_from_inferred=datetime()+duration('P1D')
                """));
        if (amendment == "tool")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (m:Message {id:'turn-2'}) SET m.tool_call_ids=['assistant']
                """));
        if (amendment == "redirect")
        {
            var rival = await store.UpsertAsync(new Fact
            {
                FactId = "rival", OwnerId = Scope.OwnerId, Subject = "Ivy Hart", Predicate = "repairs",
                Object = "radios", Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow
            });
            var changed = proposal with { ReplacesId = rival.FactId };
            third = third with { RawFacts = [changed], FilteredFacts = [changed] };
        }
        var saved = await save.PersistAsync(third, Scope.OwnerId);
        if (amendment == "redirect")
            (await store.GetByIdAsync("rival"))!.InvalidatedAtUtc.Should().BeNull();
        bool pendingCorrection = deferPending && amendment is "uncertain" or "wrong-value";
        saved.Outcomes.Count(o => o.CorrectionNeedsIdentityReview).Should().Be(pendingCorrection ? 1 : 0);
        if (pendingCorrection)
        {
            saved.Outcomes.Single(o => o.CorrectionNeedsIdentityReview).Closed.Should().BeEmpty();
            var actual = (await StoredDecisions()).Single(d => d.DecisionId == person.DecisionId);
            actual.Status.Should().Be(IdentityDecisionKind.Pending);
            proposedPairs.Should().BeEmpty("the store still needs the identity of the subject");
            var repeated = await save.PersistAsync(third, Scope.OwnerId);
            judgements.Should().Be(0, "an exact retry still lacks subject proof");
            repeated.Outcomes.Where(o => o.CorrectionNeedsIdentityReview).Select(o => o.PersistedId)
                .Should().Equal(saved.Outcomes.Single(o => o.CorrectionNeedsIdentityReview).PersistedId);
            repeated.Outcomes.SelectMany(o => o.Closed).Should().BeEmpty();
        }
        bool skipJudge = mode == "without-judge" || pendingCorrection ||
            directed && !shouldJoin && amendment is not ("disabled" or "off");
        judgements.Should().Be(skipJudge ? 0 : 1);
        if (directed && shouldJoin)
        {
            proposedPairs.Should().ContainSingle();
            proposedPairs[0].StoredMemory.Should().Contain(actor).And.Contain("radios");
            proposedPairs[0].NewMemory.Should().Contain(actor).And.Contain("lamps");
        }
        var current = (await store.FindByTripleAsync(actor, "repairs", replacement, Scope))!;
        var written = (await StoredDecisions()).Single(d => d.DecisionId == person.DecisionId);
        var old = (await store.GetByIdAsync(prior.FactId))!;
        var closed = saved.Outcomes.SelectMany(o => o.Closed).ToArray();
        if (variant == "redirect")
        {
            closed.Should().BeEmpty();
            old.InvalidatedAtUtc.Should().BeNull();
            (await store.FindByTripleAsync(actor, "repairs", "watches", Scope))!.InvalidatedAtUtc.Should().BeNull();
            return;
        }
        if (variant == "retry-deleted")
        {
            written.ConfirmedEntityId.Should().Be(id);
            closed.Should().BeEmpty();
            (await store.DeleteAsync(current.FactId, Scope)).Should().BeTrue();
            Func<Task> recreate = () => save.PersistAsync(third, Scope.OwnerId);
            await recreate.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            judgements.Should().Be(1);
            (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
            (await store.FindByTripleAsync(actor, "repairs", "lamps", Scope)).Should().BeNull();
            return;
        }
        if (mode is "declaration-before" or "declaration-retired-before")
        {
            old.InvalidatedAtUtc.Should().BeNull();
            closed.Should().BeEmpty();
            return;
        }
        if (mode is "stale-citation" or "stale-role" or "foreign-source" or "stale-prior-quote" or "reverse-foreign" or "reverse-edit" or
            "activity-edit" or "activity-expired" or "activity-offset" or "activity-foreign" or "declaration-edit" ||
            amendment is "altered" or "foreign" or "stacked")
        {
            interposed.Should().BeTrue();
            written.ConfirmedEntityId.Should().Be(id);
            old.InvalidatedAtUtc.Should().BeNull();
            closed.Should().BeEmpty();
            return;
        }
        bool keepBoth = strict && (additional || mode is "explicit" or "declined" or "without-judge");
        if (mode is "strict-prefix-intervening" or "strict-prefix-other-session")
        {
            written.ConfirmedEntityId.Should().Be(id);
            closed.Should().BeEmpty("a correction without a named old value must target the immediately preceding turn");
            old.InvalidatedAtUtc.Should().BeNull();
            current.InvalidatedAtUtc.Should().BeNull();
            return;
        }
        if (keepBoth) closed.Should().BeEmpty("the second activity never withdrew the first");
        else if (shouldClose || mode == "legacy-closure") closed.Should().Equal(prior.FactId);
        else closed.Should().BeEmpty();
        if (mode == "legacy-closure")
        {
            written.ConfirmedEntityId.Should().NotBe(id);
            old.InvalidatedAtUtc.Should().NotBeNull();
            return;
        }
        var filed = (await store.GetPersonDetailsAsync([id], [], 8, Scope)).Any(f => f.FactId == current.FactId);
        await using var read = host.CreateAsyncScope();
        var memory = read.ServiceProvider.GetRequiredService<IMemoryService>();
        async Task<RecallResult> Ask(bool throughRole, bool ranked = false, bool chat = false, bool broad = false)
        {
            string target = throughRole ? $"{source}'s {role}" : actor;
            string q = broad ? $"What does {target} do?" : $"What does {target} repair?";
            return await memory.RecallAsync(new RecallRequest
            {
                UserId = Scope.OwnerId, SessionId = chat ? "scenario" : "other", Query = q, Question = q,
                QueryEmbedding = chat ? [1, 0, 0, 0] : ranked ? [0, 1, 0, 0] : [],
                Options = new RecallOptions
                {
                    Scope = Scope, PersonDetails = true, PersonActionOnly = true, IncludeRelatedActivities = true,
                    VerifyRankedPersonActions = true, OmitWithdrawnStatements = true, ValidTime = ValidTimeMode.Current,
                    IncludeAdditivePersonActions = additional, CompleteRankedPersonPair = additional,
                    VerifyReviewedPersonActions = additional,
                    VerifyPersonActionSources = embedded || additional || declaration || activity || mode.Contains("reverse", StringComparison.Ordinal) ||
                        mode.StartsWith("scope-", StringComparison.Ordinal),
                    MaxFacts = resume ? 2 : 3, MaxRelatedPersonFacts = 2,
                    MaxRelevantMessages = chat ? 4 : 0, MaxRecentMessages = chat ? 4 : 0,
                    MaxEntities = 0, MaxRelationships = 0, MaxPreferences = 0, MaxTraces = 0, EventDetails = false,
                    MinSimilarityScore = 0
                }
            });
        }
        if (variant is not null)
        {
            closed.Should().Equal(prior.FactId);
            string mutation = variant switch
            {
                "missing-source" => "MATCH (f:Fact {id:$prior}) SET f.source_message_ids=['detached']",
                "extra" => """
                    MATCH (m:Message {id:'turn-2'})
                    UNWIND ['a','b'] AS label
                    CREATE (:Fact {id:label, owner_id:$owner, source_message_ids:[m.id]})-[:EXTRACTED_FROM]->(m)
                    """,
                "future" => "MATCH (f:Fact {id:$current}) SET f.valid_from=datetime()+duration('P2D')",
                _ => "MATCH (m:Message {id:'turn-3'}) SET m.content='Withdrawn.'"
            };
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(mutation,
                new { prior = prior.FactId, current = current.FactId, owner = Scope.OwnerId }));
            var guarded = await Ask(true, true, true);
            foreach (var section in new[] { guarded.Context.RecentMessages, guarded.Context.RelevantMessages })
            {
                section.Items.Should().NotContain(m => m.MessageId == "turn-2");
                section.Items.Should().Contain(m => m.MessageId == "turn-1" && m.Content == first);
            }
            MemoryContextFormatter.FormatRecallResult(guarded).Should().NotContain("radios");
            (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
            return;
        }
        bool Present(RecallResult result) => result.Context.RelevantFacts.Items.Any(f => f.FactId == current.FactId);
        var direct = await Ask(false);
        var related = await Ask(true);
        if (mode == "additional-mixed")
            await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                MATCH (f:Fact {owner_id:$owner})
                SET f.embedding = CASE f.id
                    WHEN $intro THEN [0.6,0.8,0.0,0.0]
                    WHEN $prior THEN [0.7,0.7,0.0,0.0]
                    WHEN $current THEN [1.0,0.0,0.0,0.0]
                    ELSE [0.8,0.6,0.0,0.0] END
                """, new { owner = Scope.OwnerId, intro = original.FactId, prior = prior.FactId, current = current.FactId }));
        var chatResult = await Ask(true, true, true);
        var prompt = MemoryContextFormatter.FormatRecallResult(chatResult);
        var result = (offered, proposal.ReplacesId == prior.FactId, written.ConfirmedEntityId == id,
            filed, old.InvalidatedAtUtc is not null, Present(direct), Present(related),
            prompt.Contains("lamps") && prompt.Contains(amend ? "repairs radios" : "radios") == (mode == "change"));
        (await store.GetByIdAsync(relationship.FactId))!.SourceMessageIds.Should().Equal("turn-1");
        (await store.GetByIdAsync(original.FactId))!.SourceMessageIds.Should().Equal("turn-1");
        old.SourceMessageIds.Should().Equal("turn-2");
        current.SourceMessageIds.Should().Equal("turn-3");
        if (keepBoth)
        {
            written.ConfirmedEntityId.Should().Be(id);
            filed.Should().BeTrue();
            old.InvalidatedAtUtc.Should().BeNull();
            current.InvalidatedAtUtc.Should().BeNull();
            var details = await store.GetPersonDetailsAsync([id], [], 8, Scope);
            details.Select(f => f.FactId).Should().Contain([prior.FactId, current.FactId]);
            if (additional)
            {
                offered.Should().BeTrue();
                proposal.ReplacesId.Should().Be(prior.FactId);
                proposal.ReplacementIsCorrection.Should().BeTrue();
                foreach (var (route, answer) in new[] { ("graph", related), ("ranked", await Ask(true, true)), ("chat", chatResult) })
                    answer.Context.RelevantFacts.Items.Select(f => f.FactId).Should().HaveCount(3, $"expected the full {route} group")
                        .And.Contain([relationship.FactId, prior.FactId, current.FactId]);
            }
            prompt.Should().Contain("radios").And.Contain("lamps");
            var links = await fixture.TransactionRunner.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync("MATCH (:Fact {id:$id})-[:SUPERSEDED_BY]->(f) RETURN f.id AS id",
                    new { id = prior.FactId });
                return await cursor.ToListAsync(r => (string)r["id"]);
            });
            links.Should().BeEmpty();
            if (mode is "additional-unindexed" or "additional-conflicting-root")
            {
                string? changed = mode == "additional-unindexed" ? null : "turn-1";
                await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                    MATCH (:IdentityDecision {id:$id})-[:HAS_IDENTITY_REVISION]->
                          (v:IdentityDecisionRevision {identity_revision:1})
                    SET v.identity_reassertion_root_id=$changed
                    """, new { id = written.DecisionId, changed }));
                if (changed is not null)
                {
                    Func<Task> corrupt = () => save.PersistAsync(third, Scope.OwnerId);
                    await corrupt.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                    (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
                    return;
                }
            }
            var retry = await save.PersistAsync(third, Scope.OwnerId);
            retry.Outcomes.SelectMany(o => o.Closed).Should().BeEmpty();
            if (additional)
            {
                retry.Outcomes.Should().ContainSingle(o =>
                    o.PersistedId == current.FactId && o.Effect == MemoryWriteEffect.AlreadyStored);
                foreach (var changed in new[]
                {
                    proposal with { ReplacesId = original.FactId },
                    proposal with { ReplacementIsCorrection = false },
                    proposal with { ReplacesId = null, ReplacementIsCorrection = false }
                })
                {
                    Func<Task> redirect = () => save.PersistAsync(third with
                    {
                        RawFacts = [changed], FilteredFacts = [changed]
                    }, Scope.OwnerId);
                    await redirect.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                }
                if (mode is "additional-settings" or "additional-no-actor" or "additional-unindexed" or
                    "additional-deleted-no-actor" or "additional-deleted-no-actor-disabled")
                {
                    bool deleted = mode.StartsWith("additional-deleted-", StringComparison.Ordinal) || mode == "additional-unindexed";
                    if (deleted) (await store.DeleteAsync(current.FactId, Scope)).Should().BeTrue();
                    var decisionIds = (await StoredDecisions()).Select(d => d.DecisionId).ToArray();
                    await using var changedHost = Start(disableReplacements: mode != "additional-deleted-no-actor");
                    await using var context = changedHost.CreateAsyncScope();
                    var changedStage = context.ServiceProvider.GetRequiredService<IPersistenceStage>();
                    var input = mode == "additional-settings" ? third : third with { RawEntities = [], IdentityPlans = [] };
                    Func<Task> unguarded = () => changedStage.PersistAsync(input, Scope.OwnerId);
                    var rejected = await Record.ExceptionAsync(unguarded);
                    if (deleted)
                    {
                        (await store.GetByIdAsync(current.FactId)).Should().BeNull();
                        var present = await fixture.TransactionRunner.ReadAsync(async runner =>
                        {
                            var cursor = await runner.RunAsync("""
                                MATCH (f:Fact {owner_id:$owner})
                                WHERE $root IN f.source_message_ids OR
                                    (f.id=$prior AND EXISTS { (f)-[:SUPERSEDED_BY]->() })
                                RETURN count(f) AS found
                                """, new { owner = Scope.OwnerId, root = "turn-3", prior = prior.FactId });
                            return (long)(await cursor.SingleAsync())["found"];
                        });
                        present.Should().Be(0);
                    }
                    rejected.Should().BeAssignableTo<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                    (await StoredDecisions()).Select(d => d.DecisionId).Should().BeEquivalentTo(decisionIds);
                }
                else if (mode == "additional-import")
                {
                    var owners = services.GetRequiredService<IMemoryOwnerDataService>();
                    var file = JsonSerializer.Deserialize<OwnerMemoryExport>(
                        JsonSerializer.Serialize(await owners.ExportAsync(Scope.OwnerId!)))!;
                    var imported = await owners.ImportAsync(file, "copy-owner");
                    var copy = await services.GetRequiredService<IIdentityDecisionRepository>()
                        .GetAsync(imported.Ids[written.DecisionId], "copy-owner");
                    var marker = copy!.Context.SourceMessageIds.Single();
                    marker.Should().NotBe("turn-3");
                    var copiedRoot = await fixture.TransactionRunner.ReadAsync(async runner =>
                    {
                        var cursor = await runner.RunAsync("""
                            MATCH (:IdentityDecision {id:$id, owner_id:'copy-owner'})-[:HAS_IDENTITY_REVISION]->
                                  (v:IdentityDecisionRevision {identity_revision:1, owner_id:'copy-owner'})
                            RETURN v.identity_reassertion_root_id AS root
                            """, new { id = copy.DecisionId });
                        return (await cursor.SingleAsync())["root"] as string;
                    });
                    copiedRoot.Should().Be(marker);
                    var destination = MemoryScope.For("copy-owner", false);
                    (await store.DeleteAsync(imported.Ids[current.FactId], destination)).Should().BeTrue();
                    var remapped = proposal with { ReplacesId = imported.Ids[prior.FactId] };
                    Func<Task> omitted = () => save.PersistAsync(third with
                    {
                        SourceMessageIds = [marker], RawEntities = [], IdentityPlans = [],
                        RawFacts = [remapped], FilteredFacts = [remapped]
                    }, "copy-owner");
                    await omitted.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                    (await store.FindByTripleAsync(actor, "repairs", "lamps", destination)).Should().BeNull();
                    (await store.GetByIdAsync(imported.Ids[prior.FactId]))!.InvalidatedAtUtc.Should().BeNull();
                }
                else if (mode.StartsWith("additional-", StringComparison.Ordinal) && mode != "additional-overlap")
                {
                    if (mode == "additional-deleted")
                        (await store.DeleteAsync(current.FactId, Scope)).Should().BeTrue();
                    else if (mode == "additional-retire")
                        (await store.InvalidateAsync(current.FactId, Scope)).Should().BeTrue();
                    else if (mode is "additional-revoke" or "additional-revoke-current")
                        await RevokeSource(mode == "additional-revoke" ? second : third);
                    else await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(
                        mode == "additional-altered" ? "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'" :
                        "MATCH (m:Message {id:'turn-2'}) CREATE (:Conversation {id:'other',user_id:'foreign'})-[:HAS_MESSAGE]->(m)"));
                    Func<Task> replay = () => save.PersistAsync(third, Scope.OwnerId);
                    await replay.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                    if (mode == "additional-retire") (await store.GetByIdAsync(current.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
                    if (mode == "additional-deleted") (await store.GetByIdAsync(current.FactId)).Should().BeNull();
                    foreach (var answer in new[] { await Ask(true), await Ask(true, true) })
                        answer.Context.RelevantFacts.Items.Select(f => f.FactId)
                            .Should().NotContain(current.FactId, "a complete group needs all three live statements");
                }
            }
            (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
            return;
        }
        if (shouldClose)
        {
            result.Should().Be((true, true, true, true, true, true, true, true));
            old.InvalidatedReason.Should().Be(mode == "change" ? "change" : "correction");
            (old.ValidUntil is not null).Should().Be(mode == "change");
            var links = await fixture.TransactionRunner.ReadAsync(async runner =>
            {
                var cursor = await runner.RunAsync("MATCH (:Fact {id:$id})-[:SUPERSEDED_BY]->(f) RETURN f.id AS id",
                    new { id = prior.FactId });
                return await cursor.ToListAsync(r => (string)r["id"]);
            });
            links.Should().Equal(current.FactId);
            if (activity)
            {
                var all = await Ask(true, broad: true);
                all.Context.RelevantFacts.Items.Select(f => f.FactId)
                    .Should().BeEquivalentTo([relationship.FactId, original.FactId, current.FactId]);
                written.ContextualEvidence!.Citations.Select(c => c.Quote).Should().Equal(correction, first);
            }
            foreach (bool through in new[] { false, true })
            {
                var withChat = through ? chatResult : await Ask(false, true, true);
                foreach (var section in new[] { withChat.Context.RecentMessages, withChat.Context.RelevantMessages })
                {
                    section.Items.Single(m => m.MessageId == "turn-1").Content.Should().Be(first);
                    section.Items.Single(m => m.MessageId == "turn-2").Content.Should().Be(mode == "change" ? later :
                        embedded ? $"{actor}, […], is the {role} of {source}." :
                        $"{priorName} […]");
                    section.Items.Single(m => m.MessageId == "turn-3").Content.Should().Be(correction);
                }
                foreach (var answer in new[] { through ? related : direct, await Ask(through, true), withChat })
                {
                    Present(answer).Should().BeTrue();
                    if (through) answer.Context.RelevantFacts.Items.Should().Contain(f => f.FactId == relationship.FactId);
                    answer.Context.RelevantFacts.Items.Should().NotContain(f => f.FactId == prior.FactId);
                    var formatted = MemoryContextFormatter.FormatRecallResult(answer);
                    formatted.Should().Contain("lamps");
                    // Retain the literal withdrawal in chat, never the old assertion.
                    formatted.Contains("radios").Should().Be((mode == "change" || amend) && ReferenceEquals(answer, withChat));
                    if (amend) formatted.Should().NotContain("repairs radios");
                }
            }
            (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-2"))!.Content.Should().Be(later);
        }
        else
        {
            old.InvalidatedAtUtc.Should().BeNull();
            (written.ConfirmedEntityId == id, filed).Should().Be((shouldJoin, shouldJoin));
            if (!shouldJoin) Present(related).Should().BeFalse();
        }
        if (shouldJoin)
        {
            var retry = await save.PersistAsync(third, Scope.OwnerId);
            judgements.Should().Be(1);
            var writes = retry.Outcomes.Where(o => o.Stage == IngestionStage.Persistence).ToArray();
            writes.Should().ContainSingle(o => o.PersistedId == current.FactId);
            writes.Should().OnlyContain(o => o.Effect == MemoryWriteEffect.AlreadyStored && o.Closed.Count == 0);
            if (citeEdit) await CheckCitedReplay(third);
            var redirected = proposal with { ReplacesId = original.FactId };
            Func<Task> redirect = () => save.PersistAsync(third with
            {
                RawFacts = [redirected], FilteredFacts = [redirected]
            }, Scope.OwnerId);
            await redirect.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            var changedKind = proposal with { ReplacementIsCorrection = !proposal.ReplacementIsCorrection };
            Func<Task> changeKind = () => save.PersistAsync(third with
            {
                RawFacts = [changedKind], FilteredFacts = [changedKind]
            }, Scope.OwnerId);
            await changeKind.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            var readded = proposal with { ReplacesId = null, ReplacementIsCorrection = false };
            Func<Task> changeToAdd = () => save.PersistAsync(third with
            {
                RawFacts = [readded], FilteredFacts = [readded], RawEntities = [], IdentityPlans = []
            }, Scope.OwnerId);
            await changeToAdd.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
            judgements.Should().Be(1);
            (await store.GetByIdAsync(original.FactId))!.InvalidatedAtUtc.Should().BeNull();
            if (mode == "declaration-unrelated")
            {
                await RevokeSource(second);
                foreach (var through in new[] { false, true })
                    Present(await Ask(through, true)).Should().BeTrue();
                return;
            }
            if (amendment == "after-shape")
            {
                Func<Task> absent = () => save.PersistAsync(third with
                {
                    RawEntities = third.RawEntities.Where(e => e.Name == actor).ToArray()
                }, Scope.OwnerId);
                await absent.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                return;
            }
            if (amendment.StartsWith("after-", StringComparison.Ordinal))
            {
                if (amendment == "after-revoke") await RevokeSource(verifiedReturn ? third : second);
                else if (amendment == "after-role") (await store.InvalidateAsync(relationship.FactId, Scope)).Should().BeTrue();
                else if (amendment == "after-actor")
                {
                    var observed = second.IdentityPlans.Single(p => p.Decision.Observation.Name == actor).Decision;
                    await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
                    {
                        DecisionId = observed.DecisionId, OperationId = "withdraw-actor", ExpectedVersion = observed.Version,
                        Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "The actor changed."
                    }, Scope.OwnerId);
                    await RetireReferenceObservation(observed);
                }
                else if (amendment == "after-delete") (await store.DeleteAsync(prior.FactId, Scope)).Should().BeTrue();
                else await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync(amendment switch
                {
                    "after-edit" => "MATCH (m:Message {id:'turn-2'}) SET m.content='Withdrawn.'",
                    "after-reflow" => "MATCH (m:Message {id:'turn-3'}) SET m.content=replace(m.content,'  ',' ')",
                    "after-expiry" => """
                        MATCH (f:Fact {owner_id:$owner,subject:$source})-[:EXTRACTED_FROM]->(:Message {id:'turn-1'})
                        SET f.valid_until=datetime('2025-01-01T00:00:00Z')
                        """,
                    "after-snapshot" => """
                        MATCH (:Message {id:'turn-2'})<-[:EXTRACTED_FROM]-(:Fact)-[:HAS_IDENTITY_BINDING]->()
                              -[:DECIDED_BY]->(d:IdentityDecision)
                        SET d.identity_target_snapshot='changed'
                        """,
                    "after-offset" => "MATCH (f:Fact)-[:EXTRACTED_FROM]->(:Message {id:'turn-2'}) SET f.metadata='{}'",
                    "after-edge" => """
                        MATCH (f:Fact)-[e:SUPERSEDED_BY]->(n:Fact)-[:EXTRACTED_FROM]->(m:Message {id:'turn-3'})
                        DELETE e
                        CREATE (f)-[:SUPERSEDED_BY]->(:Fact {id:'wrong',owner_id:f.owner_id,subject:f.subject,
                            predicate:f.predicate,object:'boats',source_message_ids:[m.id]})-[:EXTRACTED_FROM]->(m)
                        """,
                    "after-extra" => """
                        MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message {id:'turn-2'})
                        CREATE (c)-[:HAS_MESSAGE]->(:Message {id:'between',role:'assistant',content:'What?',
                            timestamp:m.timestamp+duration('PT1S'),session_id:c.session_id,conversation_id:c.id})
                        """,
                    "after-session" => """
                        MATCH (c:Conversation {id:'conversation'})-[:HAS_MESSAGE]->(m:Message)
                        SET c.session_id='another', m.session_id='another'
                        """,
                    "after-move" => "MATCH (m:Message {id:'turn-2'}) SET m.timestamp=datetime()",
                    "after-late-start" => """
                        MATCH (f:Fact)-[:EXTRACTED_FROM]->(:Message {id:'turn-2'})
                        SET f.valid_from_inferred=f.invalidated_at+duration('PT0.000001S')
                        """,
                    "after-rival" => """
                        CREATE (:Entity {id:'rival',owner_id:$owner,type:'PERSON',name:'Another Person',aliases:[$source],
                            canonical_name:'another person',created_at:datetime(),confidence:1.0})
                        """,
                    _ => throw new InvalidOperationException()
                }, new { owner = Scope.OwnerId, source }));
                foreach (var through in new[] { false, true })
                foreach (var ranked in new[] { false, true })
                    Present(await Ask(through, ranked)).Should().BeFalse();
                Present(await Ask(true, broad: true)).Should().BeFalse();
                Func<Task> replay = () => save.PersistAsync(third, Scope.OwnerId);
                await replay.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                return;
            }
            if (mode == "declaration-retired-source")
            {
                await RevokeSource(third);
                foreach (var through in new[] { false, true })
                    Present(await Ask(through, true)).Should().BeFalse();
                return;
            }
            if (mode is "reverse-revoked" or "declaration-source")
            {
                var other = third.IdentityPlans.Single(p => p.Decision.Observation.Name == source).Decision;
                await services.GetRequiredService<IIdentityDecisionRepository>().ReviewAsync(new()
                {
                    DecisionId = other.DecisionId, OperationId = "withdraw-reference", ExpectedVersion = other.Version,
                    Action = IdentityReviewAction.Revoke, Actor = "fixture:owner", Reason = "A different person was named."
                }, Scope.OwnerId);
                Func<Task> revoked = () => save.PersistAsync(third, Scope.OwnerId);
                await revoked.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                foreach (var through in new[] { false, true })
                    MemoryContextFormatter.FormatRecallResult(await Ask(through, true)).Should().NotContain("lamps");
                return;
            }
            if (mode.StartsWith("activity-live-", StringComparison.Ordinal) || mode.StartsWith("scope-live-", StringComparison.Ordinal))
            {
                if (mode is "activity-live-role" or "scope-live-role")
                    await store.UpsertAsync(new Fact
                    {
                        FactId = "other", OwnerId = Scope.OwnerId, Subject = source, Predicate = role,
                        Object = "Max Doyle", Confidence = 1, SourceMessageIds = ["source"], CreatedAtUtc = DateTimeOffset.UtcNow
                    });
                else
                    await fixture.TransactionRunner.WriteAsync(async runner => await runner.RunAsync("""
                        CREATE (:Entity {id:'rival',owner_id:$owner,type:$type,name:'Other Name', aliases:[$source],
                            canonical_name:'other name', created_at:datetime(),confidence:1.0})
                        """, new { owner = Scope.OwnerId, source, type = mode.EndsWith("-rival", StringComparison.Ordinal) ? "PERSON" : "ORGANIZATION" }));
                Func<Task> disputed = () => save.PersistAsync(third, Scope.OwnerId);
                await disputed.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                foreach (var through in new[] { false, true }) Present(await Ask(through, true)).Should().BeFalse();
                if (mode == "scope-live-ordinary")
                {
                    // Reopen a pre-existing, canonical correction without the optional writer feature.
                    await using var earlier = Host(conversationalPolicies: true, fullNameMentions: true,
                        configure: s => s.Configure<IdentityResolutionOptions>(o => o.ConfirmPeopleByPriorFact = true));
                    await using var scope = earlier.CreateAsyncScope();
                    var reader = (IRelatedPersonRepository)scope.ServiceProvider.GetRequiredService<IFactRepository>();
                    var live = await reader.ReadLivePersonHitsAsync([], [current.FactId], Scope.OwnerId!, DateTimeOffset.UtcNow);
                    live.Should().ContainSingle(f => f.FactId == current.FactId);
                }
                return;
            }
            if (mode is "activity-withdrawn" or "declaration-revoke")
            {
                (await store.InvalidateAsync(original.FactId, Scope)).Should().BeTrue();
                Func<Task> ungrounded = () => save.PersistAsync(third, Scope.OwnerId);
                await ungrounded.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                foreach (var through in new[] { false, true }) Present(await Ask(through, true)).Should().BeFalse();
                return;
            }
            if (shouldClose)
            {
                Func<Task> stale = () => save.PersistAsync(second, Scope.OwnerId);
                await stale.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                var previous = (await store.FindByTripleAsync(actor, "repairs", "radios", Scope))!;
                previous.FactId.Should().Be(old.FactId);
                previous.InvalidatedAtUtc.Should().Be(old.InvalidatedAtUtc);
                previous.InvalidatedReason.Should().Be(old.InvalidatedReason);
                previous.SourceMessageIds.Should().Equal("turn-2");
                (await store.InvalidateAsync(current.FactId, Scope)).Should().BeTrue();
                Func<Task> withdrawn = () => save.PersistAsync(third, Scope.OwnerId);
                await withdrawn.Should().ThrowAsync<AgentMemory.Abstractions.Exceptions.MemoryIngestionException>();
                (await store.GetByIdAsync(current.FactId))!.InvalidatedAtUtc.Should().NotBeNull();
                var after = await Ask(true, true, true);
                foreach (var section in new[] { after.Context.RecentMessages, after.Context.RelevantMessages })
                    section.Items.Single(m => m.MessageId == "turn-3").Content.Should().NotContain("lamps");
                MemoryContextFormatter.FormatRecallResult(after).Should().NotContain("lamps");
                (await services.GetRequiredService<IMessageRepository>().GetByIdAsync("turn-3"))!.Content.Should().Be(correction);
            }
        }
        if (pendingCorrection)
        {
            // Confirming the person does not approve the proposed withdrawal.
            var reviews = services.GetRequiredService<IIdentityDecisionRepository>();
            written.PendingEntityIds.Should().Contain(id);
            var confirm = new IdentityReviewRequest
            {
                DecisionId = written.DecisionId, OperationId = "review-person", ExpectedVersion = written.Version,
                Action = IdentityReviewAction.Confirm, CandidateEntityId = id,
                Actor = "fixture:owner", Reason = "The later observation names the same person."
            };
            Func<Task> foreign = () => reviews.ReviewAsync(confirm, "another-owner");
            await foreign.Should().ThrowAsync<InvalidOperationException>();
            var decision = (await reviews.ReviewAsync(confirm, Scope.OwnerId)).CurrentDecision;
            decision.Version.Should().Be(written.Version + 1);
            Func<Task> stale = () => reviews.ReviewAsync(confirm with
            {
                OperationId = "revoke-old-version", Action = IdentityReviewAction.Revoke, CandidateEntityId = null
            }, Scope.OwnerId);
            await stale.Should().ThrowAsync<InvalidOperationException>();
            (await StoredDecisions()).Single(d => d.DecisionId == written.DecisionId)
                .ConfirmedEntityId.Should().Be(id);
            (await store.GetByIdAsync(prior.FactId))!.InvalidatedAtUtc.Should().BeNull();
            (await store.GetByIdAsync(current.FactId))!.InvalidatedAtUtc.Should().BeNull();
            judgements.Should().Be(0);
        }
    }
}
