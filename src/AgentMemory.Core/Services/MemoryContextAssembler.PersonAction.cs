using System.Diagnostics;
using System.Globalization;
using System.Text;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Resolution;
using AgentMemory.Core.Services.Budgeting;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    // Match a whole question. The name page and the stored role still have
    // to account for the entire subject between the question and its verb.
    private static (string Subject, string Verb)? PersonAction(string question, bool includeActivities, bool verify, bool strict)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 512) return null;
        var words = question.Trim().TrimEnd('?').Replace('’', '\'').ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (strict && CurrentObjectRequest(question, words, includeActivities) is { } request) return request;
        return ParseAction(words, includeActivities) ?? (verify ? RoleObjectQuestion(words, includeActivities) : null);
    }

    // Unwrap a complete object request only for the strict, source-checked
    // route. Keep the grammatical subject whole. A topic or a fragment of
    // a longer question cannot authorize an answer.
    private static (string Subject, string Verb)? CurrentObjectRequest(string question, string[] words, bool includeActivities)
    {
        if (words.Length < 6) return null;
        bool embedded = true;
        int start = words switch
        {
            ["what", "is", "it", ..] => 3,
            ["what" or "which", "kind" or "kinds" or "type" or "types", "of",
                "things" or "objects" or "items", "does", ..] => 5,
            _ => 0
        };
        if (start == 0)
        {
            // An embedded clause keeps declarative word order.
            int at = words is ["please", ..] ? 1 : 0;
            int request = words.AsSpan(at) switch
            {
                ["tell" or "remind" or "show", "me", ..] => 2,
                ["can" or "could" or "would", "you", "tell" or "remind" or "show", "me", ..] => 4,
                ["can" or "could" or "would", "you", "please", "tell" or "remind" or "show", "me", ..] => 5,
                ["do", "you", "know", ..] => 3,
                _ => 0
            };
            if (request == 0 || words.AsSpan(at + request) is not ["what", "it", "is", ..]) return null;
            start = at + request + 3;
        }
        else embedded = start == 3;
        if (embedded && start < words.Length && words[start] == "that") start++;
        if (words.Length < start + 3) return null;
        string[] body = words[start..];
        if (body[^1].EndsWith('.')) body[^1] = body[^1][..^1];
        if (body[^1].Length < 2 || !body[^1].All(char.IsLetter)) return null;
        string[] requestWords = embedded ? ["do", "you", "know", "what", .. body] : ["what", "does", .. body];
        if (body.Contains("of") || body.Any(w => w.EndsWith("'s", StringComparison.Ordinal)))
            return RoleObjectQuestion(requestWords, includeActivities);

        // Parse the complete time qualifier before checking the original
        // casing of the name. Never drop an arbitrary word after a name.
        if (ParseAction(requestWords, includeActivities) is not { } parsed) return null;
        var original = question.Trim().TrimEnd('?').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int count = parsed.Subject.Count(c => c == ' ') + 1;
        return original.Length == words.Length && PersonQualifier.FullName(string.Join(" ", original, start, count))
            ? parsed : null;
    }

    // Keep the entire object question inside a request. Only the framing
    // changes. The role and both names still need independent graph proof.
    private static (string Subject, string Verb)? RoleObjectQuestion(string[] words, bool includeActivities)
    {
        if (words.Length < 4 || !words.Any(w => w.EndsWith("'s", StringComparison.Ordinal) || w == "of"))
            return null;
        if (words[^1].EndsWith('.')) words = [.. words[..^1], words[^1][..^1]];
        if (words[^1] == "please")
        {
            words = words[..^1];
            if (words[^1].EndsWith(',')) words[^1] = words[^1][..^1];
        }
        if (words is ["please", ..]) words = words[1..];
        bool embedded = true;
        int start;
        if (words is ["what" or "which", ..])
        {
            embedded = words is ["what", "is", "it", "that", ..];
            start = words switch
            {
                ["what", "is", "it", "that", ..] => 4,
                ["what", "does", ..] => 2,
                ["what", "exactly", "does", ..] or
                ["what" or "which", "items" or "things" or "objects", "does", ..] => 3,
                _ => 0
            };
        }
        else
        {
            start = words switch
            {
                ["tell" or "remind" or "show", "me", "what", ..] => 3,
                ["can" or "could" or "would", "you", "tell" or "remind" or "show", "me", "what", ..] => 5,
                ["can" or "could" or "would", "you", "please", "tell" or "remind" or "show", "me", "what", ..] => 6,
                ["do", "you", "know", "what", ..] => 4,
                ["do", "you", "happen", "to", "know", "what", ..] => 6,
                ["i'd", "like", "to", "know", "what", ..] => 5,
                ["i", "would", "like", "to", "know", "what", ..] => 6,
                _ => 0
            };
        }
        if (start == 0 || start >= words.Length) return null;
        string[] canonical = embedded ? ["do", "you", "know", "what", .. words[start..]] :
            ["what", "does", .. words[start..]];
        if (ParseAction(canonical, includeActivities) is not { } ask) return null;
        // Never shorten a typed object, a longer name or an extra clause.
        // Only a whole, known relation can qualify the named subject.
        var parts = ask.Subject.Split(' ');
        var of = parts is ["the", _, "of", ..];
        if (of && canonical.Contains("currently")) return null;
        if (parts.Length < (of ? 5 : 3) || !of && !parts[^2].EndsWith("'s", StringComparison.Ordinal)) return null;
        var role = of ? parts[1] : parts[^1];
        var name = of ? parts[3..] : parts[..^1];
        if (!of) name[^1] = name[^1][..^2];
        return name.Length <= 4 && name.All(w => w.Length >= 2 && w.All(char.IsLetter)) &&
            IdentityRelationCue.Relation(role) is not null ? ask : null;
    }

    // Keep an object restriction outside the name and verb lookup. It can
    // veto a unique verified result, never choose between people or facts.
    private sealed record LiteralObject(string Subject, string Verb, string Noun, bool Kind, bool Related)
    {
        internal static LiteralObject? Read(string question)
        {
            if (string.IsNullOrWhiteSpace(question) || question.Length > 512) return null;
            var text = question.Trim().Replace('’', '\'');
            if (text.EndsWith('?')) text = text[..^1];
            var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 6) return null;
            var lower = words.Select(w => w.ToLowerInvariant()).ToArray();
            // Apply only an explicit present suffix. Keep the noun and
            // whole subject for the same checks as the unqualified request.
            int trailing = PresentSuffix(lower);
            if (trailing != 0)
            {
                lower = lower[..^trailing];
                words = words[..^trailing];
                if (PresentSuffix(lower) != 0 || lower[^2] == "currently") return null;
            }
            int start = lower switch
            {
                ["what" or "which", "kind" or "kinds" or "type" or "types", "of", _, "does", ..] => 5,
                ["what" or "which", _, "does", ..] => 3,
                _ => 0
            };
            if (start == 0 || words.Length < start + 3) return null;
            string noun = lower[start - 2], verb = lower[^1];
            if (noun is "items" or "things" or "objects" or "exactly" || noun.Length < 2 || !noun.All(char.IsLetter) ||
                verb is "do" or "does" || verb.Length < 2 || !verb.All(char.IsLetter)) return null;
            string subject = string.Join(" ", lower[start..^1]);
            bool related = subject.Contains("'s ", StringComparison.Ordinal) || subject.StartsWith("the ", StringComparison.Ordinal);
            if (related)
            {
                if (RoleObjectQuestion(["what", "does", .. lower[start..]], true) != (subject, verb)) return null;
                var name = words[start..^1];
                if (name is [_, _, _, ..] && lower[start] == "the" && lower[start + 2] == "of") name = name[3..];
                else
                {
                    if (name.Length < 3 || !name[^2].EndsWith("'s", StringComparison.Ordinal)) return null;
                    name = name[..^1];
                    name[^1] = name[^1][..^2];
                }
                if (!PersonQualifier.FullName(string.Join(' ', name))) return null;
            }
            else if (!PersonQualifier.FullName(string.Join(' ', words[start..^1]))) return null;
            return new(subject, verb, noun, start == 5, related);
        }

        // A first hit can suggest a route. The graph must independently
        // prove the same relationship, actor and activity before adding its other half.
        internal bool MayComplete(Fact hit) => Related && (Matches(hit) ||
            IdentityRelationCue.CanDescribeKnownPerson(hit.Predicate) &&
            (Subject == $"{hit.Subject.ToLowerInvariant()}'s {hit.Predicate}" ||
             Subject == $"the {hit.Predicate} of {hit.Subject.ToLowerInvariant()}"));

        internal bool Matches(Fact fact)
        {
            if (!PersonQualifier.Action(fact.Predicate, fact.Object) ||
                PersonQualifier.UncertainAction(fact.Predicate, fact.Object) ||
                !PersonActionEvidence.MayAnswer(fact.Predicate, Verb)) return false;
            var words = fact.Object.Split(' ');
            int first = words[0] is "the" or "an" or "a" ? 1 : 0;
            return words[^1] == Noun && (Kind ? words.Length - first == 2 : words.Length - first is 1 or 2);
        }
    }

    // Only nominate an existing role and activity for verification. A phrase
    // inside a longer request cannot establish what else the caller asked for.
    private static (string Subject, string Verb)? MentionedRoleActivity(string question, IReadOnlyList<Fact> ranked,
        HashSet<string> holders)
    {
        if (ranked.Count is < 2 or > 64 || string.IsNullOrWhiteSpace(question) || question.Length > 512) return null;
        string text = question.Replace('’', '\'');
        var tokens = PersonMentions.Tokens(text).ToArray();
        string? folded = null;
        foreach (var role in ranked)
        {
            if (role.Subject.Length > 512 || IdentityRelationCue.Relation(role.Predicate) is null ||
                role.Subject.Normalize().Split(' ') is not { Length: >= 2 and <= 4 } name ||
                name.Any(w => w.Length < 2 || !w.All(char.IsLetter))) continue;
            if (Match($"{role.Subject}'s {role.Predicate}", name.Length, 0, role.Object) is { } first) return first;
            if (Match($"the {role.Predicate} of {role.Subject}", name.Length, 3, role.Object) is { } second) return second;
        }
        return null;

        (string, string)? Match(string phrase, int length, int offset, string holder)
        {
            string surface = text;
            int start = surface.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
            bool literal = start >= 0;
            if (!literal)
            {
                surface = folded ??= RoleComparisonText(text);
                phrase = RoleComparisonText(phrase);
                start = surface.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
            }
            int end = start + phrase.Length;
            if (start < 0 || start > 0 && !char.IsWhiteSpace(surface[start - 1]) ||
                end < surface.Length && !char.IsWhiteSpace(surface[end]) && surface[end] is not ('?' or '.' or ',' or '!')) return null;
            int at = PersonMentions.Tokens(surface[..start]).Count();
            if (at + offset + length > tokens.Length || PersonMentions.Bordered(tokens, at + offset, length)) return null;
            // A separate reference to the holder can name a different person.
            // An excluded role is not the subject of a later question.
            if (PersonMentions.Key(holder) is { } key && key.Contains(' ') &&
                !PersonMentions.Mentions(text, [holder]) &&
                (at == 0 || tokens[at - 1].Word is not ("ignore" or "except" or "exclude" or "not" or "excluding")))
                holders.Add(key);
            // Folded text can only nominate the holder for an ambiguity
            // check. Never turn it into a request for a specific activity.
            if (!literal) return null;
            int next = at + length + (offset == 0 ? 2 : 3);
            if (next >= tokens.Length || !tokens[next].Joined || tokens[next].SentenceStart) return null;
            if (tokens[next].Word.EndsWith("ly", StringComparison.Ordinal) ||
                tokens[next].Word is "often" or "always") next++;
            if (next >= tokens.Length || !tokens[next].Joined || tokens[next].SentenceStart) return null;
            string verb = tokens[next].Word;
            var ask = (phrase.ToLowerInvariant(), verb);
            return verb.Length >= 2 && verb.All(char.IsLetter) && verb is not ("do" or "does" or "is" or "has") &&
                RankedRoleActions(ask, ranked, null).Length > 0 ? ask : null;
        }
    }

    // Keep punctuation and sentence boundaries. A token-only comparison
    // would read a comma as a space or a lone s as a possessive.
    private static string RoleComparisonText(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (category == UnicodeCategory.NonSpacingMark) continue;
            if (c == '\t' || category == UnicodeCategory.SpaceSeparator)
            {
                if (result.Length == 0 || result[^1] != ' ') result.Append(' ');
            }
            else result.Append(c);
        }
        return result.ToString();
    }

    // A verb can be separated from a role or a direct name. Neither the
    // wording nor a ranked activity can distinguish two people. Never add
    // or replace facts here. For a bare name require a matching activity.
    private async Task<Fact[]> DisputedHitsAsync(string question, HashSet<string> holders, IReadOnlyList<Fact> ranked,
        string[]? directWords, MemoryScope scope, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        var candidates = ranked.Where(f => PersonMentions.Key(f.Subject) is { } name && holders.Contains(name) &&
            PersonQualifier.Action(f.Predicate, f.Object)).ToArray();
        if (candidates.Length == 0) return [];
        // A verb elsewhere can narrow the check. It cannot authorize an
        // answer or justify dropping a different activity by the holder.
        var words = directWords ?? PersonMentions.Tokens(question).Select(t => t.Word).Distinct(StringComparer.Ordinal).ToArray();
        var matching = candidates.Where(f => words.Any(w => PersonActionEvidence.MayAnswer(f.Predicate, w))).ToArray();
        if (directWords is not null && matching.Length == 0) return [];
        if (matching.Length > 0) candidates = matching;
        return await AmbiguousHitsAsync(candidates, null, scope, remaining, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Fact[]> AmbiguousHitsAsync(Fact[] candidates, IReadOnlyList<PersonMentions.Person>? known,
        MemoryScope scope, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (known is not null) return Shared(known);
        if (remaining <= TimeSpan.Zero) return candidates;
        using var expiry = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var read = Observed(_longTerm.GetPersonNamesPageAsync(PersonMentions.MaxPeopleRead, scope, token));
            var page = await read.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (page.BoundReached || page.People.Any(p => !p.Complete)) return candidates;
            return Shared(page.People.Select(p => new PersonMentions.Person(p.EntityId, p.Surfaces)));
        }
        catch (OperationCanceledException) when (expiry?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            RelatedOutcome("read_timeout");
            return candidates;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelatedOutcome("read_error");
            return candidates;
        }

        Fact[] Shared(IEnumerable<PersonMentions.Person> people)
        {
            var keys = candidates.Select(f => PersonMentions.Key(f.Subject)).OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            var shared = people.SelectMany(p => p.Surfaces.Select(s => (Name: PersonMentions.Key(s), p.Id)))
                .Where(e => e.Name is not null && keys.Contains(e.Name))
                .GroupBy(e => e.Name, StringComparer.Ordinal)
                .Where(g => g.Select(e => e.Id).Distinct(StringComparer.Ordinal).Skip(1).Any())
                .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            return [.. candidates.Where(f => shared.Contains(PersonMentions.Key(f.Subject)))];
        }
    }

    private static int PresentSuffix(string[] words) => words switch
    {
        [.., "these", "days"] or [.., "at", "present"] => 2,
        [.., "currently" or "now" or "nowadays"] => 1,
        _ => 0
    };

    private static (string Subject, string Verb)? ParseAction(string[] words, bool includeActivities)
    {
        // A trailing time phrase qualifies the request. The existing
        // "currently ... these days" form remains valid.
        bool theseDays = words is [.., "these", "days"];
        int trailing = PresentSuffix(words);
        if (trailing != 0) words = words[..^trailing];
        var start = words switch
        {
            ["what", "does", ..] => 2,
            ["do", "you", "know", "what", ..] => 4,
            ["can" or "could", "you", "tell", "me", "what", ..] => 5,
            _ => 0
        };
        if (start == 0 || words.Length < start + 2 || !words[^1].All(char.IsLetter)) return null;
        // Embedded questions do not have a present-tense auxiliary. Require a
        // third-person ending instead of accepting a past or progressive verb.
        if (start != 2 && !words[^1].EndsWith('s')) return null;
        if (trailing != 0 && !theseDays && words[^2] == "currently") return null;
        // In the "role of name" form an apparent adverb may be the last
        // word of a longer name. Never shorten it to authorize a group.
        if (includeActivities && words[^1] is "do" or "does" && words[^2] == "currently" && words[start] == "the")
            return null;
        var end = words[^2] == "currently" ? words.Length - 2 : words.Length - 1;
        if (end <= start) return null;
        return (string.Join(' ', words[start..end]), words[^1]);
    }

    // A name page is needed to tell an alternate spelling from an unrelated
    // person with the same role. Before that read, check only the shape.
    private static Fact[] RankedRoleActions((string Subject, string Verb) ask, IReadOnlyList<Fact> ranked,
        IReadOnlyDictionary<string, string>? subjects)
    {
        if (ranked.Count < 2) return [];
        var holders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var role in ranked)
        {
            var name = MemoryTripleCanonicalizer.CanonicalValue(role.Subject);
            var predicate = MemoryTripleCanonicalizer.Canonical(role.Predicate);
            if (name.Length == 0 || predicate.Length == 0) continue;
            var suffix = "'s " + predicate;
            var prefix = "the " + predicate + " of ";
            var source = ask.Subject.EndsWith(suffix, StringComparison.Ordinal) ? ask.Subject[..^suffix.Length] :
                ask.Subject.StartsWith(prefix, StringComparison.Ordinal) ? ask.Subject[prefix.Length..] : "";
            if (source.Length == 0) continue;
            if (subjects is not null && name.Replace('’', '\'') != source &&
                (!subjects.TryGetValue(name, out var owner) || !subjects.TryGetValue(source, out var requested) ||
                    owner != requested)) continue;
            var holder = MemoryTripleCanonicalizer.CanonicalValue(role.Object);
            if (holder.Length > 0 && holder != name) holders.Add(holder);
        }
        if (holders.Count == 0) return [];
        return [.. ranked.Where(f => holders.Contains(MemoryTripleCanonicalizer.CanonicalValue(f.Subject)) &&
            !PersonActionEvidence.PossibleWithdrawal(f.Predicate) && PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb))];
    }
    private static bool CurrentOwnedDetail(Fact f, string owner, DateTimeOffset now) =>
        f.OwnerId == owner && f.InvalidatedAtUtc is null && f.CreatedAtUtc <= now &&
        (f.ValidFrom ?? f.OccurredOn ?? f.CreatedAtUtc) <= now && (f.ValidUntil is null || f.ValidUntil > now);

    // Check withdrawals, qualifications and competing answers before taking
    // a single item. A cap of one must never decide between two live answers.
    private static Fact? SinglePersonAction(string subject, string verb, IReadOnlyList<Fact> candidates,
        string owner, DateTimeOffset now)
    {
        if (candidates.Any(f => !CurrentOwnedDetail(f, owner, now) || PersonActionEvidence.PossibleWithdrawal(f.Predicate) ||
            !string.Equals(f.Subject, subject, StringComparison.OrdinalIgnoreCase))) return null;
        if (FocusRelated(verb, subject, candidates, candidates, now) is not [var answer]) return null;
        if (candidates.Any(other => other.FactId != answer.FactId &&
            PersonActionEvidence.MayAnswer(other.Predicate, verb))) return null;
        return answer;
    }

    // A ranked copy saves space only after an independent read verifies it.
    internal static bool SameRankedEvidence(Fact hit, Fact verified, string owner, DateTimeOffset now) =>
        CurrentOwnedDetail(hit, owner, now) && CurrentOwnedDetail(verified, owner, now) &&
        RelatedPersonRoute.SameEvidence(hit, verified);

    // At most one side of the pair may need completing. A possible action
    // reserves a slot for its role, but the graph must still verify the action.
    internal static int? RequiredActionSlots(IReadOnlyList<Fact> ranked, Fact role, IReadOnlyList<string> endpointKeys,
        string verb, string owner, DateTimeOffset now, out Fact? rankedAction)
    {
        bool seen = false;
        rankedAction = null;
        foreach (var hit in ranked)
        {
            if (!CurrentOwnedDetail(hit, owner, now)) return null;
            if (hit.FactId == role.FactId)
            {
                if (seen || !SameRankedEvidence(hit, role, owner, now)) return null;
                seen = true;
            }
            else if (endpointKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(hit.Object))) return null;
            else if (endpointKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(hit.Subject)))
            {
                if (rankedAction is not null || !string.Equals(hit.Subject, role.Object, StringComparison.OrdinalIgnoreCase) ||
                    PersonActionEvidence.PossibleWithdrawal(hit.Predicate) ||
                    !PersonActionEvidence.MayAnswer(hit.Predicate, verb)) return null;
                rankedAction = hit;
            }
        }
        if (rankedAction is { } candidate)
            return seen || ranked.Count(f => f.FactId == candidate.FactId) != 1 ? null : 1;
        return seen ? 1 : 2;
    }

    // Search hits retain their positions. Never substitute a graph copy
    // for a changed hit or let an unrelated hit fund part of this group.
    internal static IReadOnlyList<Fact> MissingActivities(Fact role, IReadOnlyList<Fact> verified,
        IReadOnlyList<Fact> ranked, string owner, DateTimeOffset now, int space, bool allowSingle = false)
    {
        Fact[] answer = [role, .. verified];
        if (verified.Count < (allowSingle ? 1 : 2) || ranked.Count >= answer.Length ||
            answer.Any(f => !CurrentOwnedDetail(f, owner, now)) ||
            answer.Select(f => f.FactId).Distinct(StringComparer.Ordinal).Count() != answer.Length) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var hit in ranked)
        {
            var live = answer.FirstOrDefault(f => f.FactId == hit.FactId);
            if (live is null || !seen.Add(hit.FactId) || !SameRankedEvidence(hit, live, owner, now) ||
                !(live == role ? SourceQuoteMetadata.SameWholeQuote(hit.Metadata, live.Metadata) :
                    SourceQuoteMetadata.SameVerifiedRange(hit.Metadata, live.Metadata))) return [];
        }
        var missing = answer.Where(f => !seen.Contains(f.FactId)).ToArray();
        return ContextBudgetEstimator.EstimateChars(missing) <= space ? missing : [];
    }

    // A direct question may have just one ranked hit. Name folding can
    // nominate a hit for verification but cannot authorize its inclusion.
    private static Fact[] RankedDirectActions((string Subject, string Verb) ask, IReadOnlyList<Fact> ranked)
    {
        if (ranked.Count == 0 || ask.Verb is "do" or "does" ||
            ask.Subject.Split(' ') is not { Length: >= 2 and <= 4 } words ||
            words.Any(w => w.Length < 2 || !w.All(char.IsLetter)) ||
            PersonMentions.Key(ask.Subject) is not { } key) return [];
        return [.. ranked.Where(f => PersonMentions.Key(f.Subject) == key &&
            !PersonActionEvidence.PossibleWithdrawal(f.Predicate) && PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb))];
    }

    // A missed question frame must not let ordinary search bypass a pending
    // assignment. Require an adjacent activity and respect the normal name
    // boundaries. This can only nominate existing hits for the same check.
    private static (string Subject, string Verb)? MentionedActivity(string question, IReadOnlyList<Fact> ranked,
        Dictionary<string, string[]> mentioned)
    {
        if (ranked.Count == 0 || string.IsNullOrWhiteSpace(question) || question.Length > 512) return null;
        var names = ranked.Select(f => PersonMentions.Key(f.Subject)).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var tokens = PersonMentions.Tokens(question).ToArray();
        var words = tokens.Select(t => t.Word).ToArray();
        for (int start = 0; start < words.Length - 1; start++)
        {
            if (start > 0 && words[start - 1] == "of") continue;
            for (int end = start + 1; end < words.Length && end < start + 4; end++)
            {
                if (!tokens[end].Joined || tokens[end].SentenceStart) break;
                var length = end - start + 1;
                var name = string.Join(' ', words, start, length);
                if (!names.Contains(name) || PersonMentions.Bordered(tokens, start, length)) continue;
                int at = end + 1;
                if (ranked.Count <= 64 && at < words.Length && words[at] != "s" &&
                    (start == 0 || words[start - 1] is not ("ignore" or "except" or "exclude" or "not" or "excluding")))
                {
                    // A verb about an earlier subject is not evidence against
                    // this one. Stop at a new name or a change of subject.
                    int stop = at;
                    while (stop < words.Length && words[stop] is not ("while" or "whereas" or "but") &&
                        !(tokens[stop].Capitalized && stop + 1 < tokens.Length && tokens[stop + 1].Capitalized &&
                            tokens[stop + 1].Joined))
                    {
                        if (tokens[stop].SentenceStart && !words.Skip(stop).Take(5).Any(w => w is "he" or "she" or "they"))
                            break;
                        stop++;
                    }
                    mentioned[name] = [.. ActionSlots(at, stop)];
                }
                if (at < words.Length && tokens[at].Joined &&
                    (words[at].EndsWith("ly", StringComparison.Ordinal) || words[at] is "often" or "always")) at++;
                if (at < words.Length && tokens[at].Joined && !tokens[at].SentenceStart &&
                    Matches(name, words[at])) return (name, words[at]);
                // A short inverted request can put the activity first.
                if (start == 3 && words[1] == "what" && words[2] is "for" or "in" &&
                    Matches(name, words[0])) return (name, words[0]);
            }
        }
        return null;

        bool Matches(string name, string verb) => verb.Length >= 2 && verb.All(char.IsLetter) &&
            verb is not ("is" or "are" or "has" or "have") && RankedDirectActions((name, verb), ranked).Length > 0;

        // A later matching word might be a noun or another person's verb.
        // Only check the named subject's predicate and a direct infinitive.
        // An explicit pronoun may resume the subject in the next sentence.
        IEnumerable<string> ActionSlots(int at, int stop)
        {
            int next = at;
            while (next < stop && !tokens[next].SentenceStart) next++;
            foreach (var word in Predicate(at, next)) yield return word;
            if (next == stop) yield break;
            for (int i = next; i < Math.Min(next + 5, stop); i++)
            {
                if (i > next && (tokens[i].SentenceStart || tokens[i].Capitalized && words[i] != "i")) break;
                if (words[i] is not ("he" or "she" or "they")) continue;
                foreach (var word in Predicate(i + 1, stop)) yield return word;
                yield break;
            }
        }

        IEnumerable<string> Predicate(int at, int stop)
        {
            while (at < stop && tokens[at].Joined &&
                (words[at].EndsWith("ly", StringComparison.Ordinal) ||
                    words[at] is "still" or "often" or "always" or "now" or "also" or "can" or "does" or "do"))
                at++;
            if (at >= stop || !tokens[at].Joined) yield break;
            yield return words[at];
            if (at + 2 < stop && words[at + 1] == "to" && tokens[at + 1].Joined && tokens[at + 2].Joined)
                yield return words[at + 2];
        }
    }

    // Ordinary search, namesake handling, reranking and budgeting go first.
    // Reuse the bounded person lookup without treating a search hit as proof.
    // Reconcile graph copies with the final page. A late veto, a stale
    // search hit or a missing member cannot certify a partial group.
    private static Fact[]? SelectedPersonAnswer(Fact[] evidence, IReadOnlyList<Fact> facts, string owner, DateTimeOffset now)
    {
        if (evidence.Length is < 2 or > 9 ||
            evidence.Select(f => f.FactId).Distinct(StringComparer.Ordinal).Count() != evidence.Length) return null;
        for (int i = 0; i < evidence.Length; i++)
        {
            var verified = evidence[i];
            if (facts.Where(f => f.FactId == verified.FactId).ToArray() is not [var selected] ||
                !CurrentOwnedDetail(selected, owner, now) || !CurrentOwnedDetail(verified, owner, now) ||
                !RelatedPersonRoute.SameAnswerEvidence(selected, verified)) return null;
            evidence[i] = selected;
        }
        return evidence;
    }

    private IReadOnlyList<Fact>? AnswerForGate(Fact[] evidence, IReadOnlyList<Fact> facts, string owner,
        RankedRoleCheck? proof, TimeSpan? budget, Stopwatch? clock, bool captureExcerpt,
        IReadOnlyList<Message> recent, IReadOnlyList<Message> relevant)
    {
        var members = SelectedPersonAnswer(evidence, facts, owner, _clock.GetUtcNow());
        if (members is null || proof is not { VerifySources: true }) return members;
        var excerpt = captureExcerpt && _identity?.CheckPreviousRole == true && proof.VerifiedRoute is not null
            ? ReturningActivityExcerpt(members, facts, recent, relevant) : null;
        return WatchPersonAnswer(members, owner, proof, budget, clock, excerpt);
    }

    // Only a live selected pair can nominate a boundary. Reuse the
    // narrower "same relative" reader. The gate checks every original
    // copy and the vote before using this boundary on the retained page.
    internal static ActivityExcerpt? ReturningActivityExcerpt(IReadOnlyList<Fact> members, IReadOnlyList<Fact> facts,
        IReadOnlyList<Message> recent, IReadOnlyList<Message> relevant)
    {
        if (members is not [var role, var action] || role.Object != action.Subject ||
            role.SourceMessageIds is not [var prior] || string.IsNullOrWhiteSpace(prior) ||
            action.SourceMessageIds is not [var id] || string.IsNullOrWhiteSpace(id) || prior == id ||
            facts.Any(f => !ReferenceEquals(f, action) && f.SourceMessageIds.Contains(id))) return null;
        var message = recent.FirstOrDefault(m => m.MessageId == id) ?? relevant.FirstOrDefault(m => m.MessageId == id);
        if (message is not { Role: "user", InvalidatedAtUtc: null } ||
            !RelatedPersonRoute.QuotesWholeMessage(action, message.Content.Length) ||
            PreviousPersonRole.ReadSameRelative(message.Content, action.Subject, action.Predicate, action.Object)
                is not { } parsed || parsed.Role != role.Predicate) return null;
        return new(message, parsed.SubjectEnd);
    }

    // A late addition and a decision made outside the reader both need
    // fresh sources and names. Neither requires another ranking or vote.
    private LivePersonAnswer WatchPersonAnswer(Fact[] members, string owner, RankedRoleCheck proof,
        TimeSpan? budget, Stopwatch? clock, ActivityExcerpt? excerpt = null)
    {
        var saved = proof.VerifiedRoute;
        var independent = proof.IndependentHits;
        var check = new RankedRoleCheck(proof.Repository, true)
        {
            RoleId = members[0].FactId, Activities = members[1..], ReviewCheck = proof.ReviewCheck,
            HolderHits = independent
        };
        return new LivePersonAnswer(members, independent, async (checkAnswer, token) =>
        {
            IReadOnlyList<Fact> selected = !checkAnswer ? independent :
                independent.Count == 0 ? members : [.. members, .. independent];
            var result = await CheckSelectedSourcesAsync(check, selected, ([], []), owner,
                Remaining(budget, clock), token).ConfigureAwait(false);
            if (!checkAnswer) return result.Removed;
            var refused = result.Removed.Where(f => independent.Any(other => other.FactId == f.FactId)).ToArray();
            if (refused.Length != result.Removed.Length ||
                !await RouteStillCurrentAsync(saved, members[0], owner, budget, clock, token).ConfigureAwait(false))
                return [.. members, .. refused];
            return refused;
        }, excerpt);
    }

    // Repeat the bounded proof after the selected-source check. A competing
    // claim can invalidate the set without changing any of its members.
    private async Task<bool> RouteStillCurrentAsync(
        (RelatedRequest Route, string Question, IReadOnlyList<Fact> Activities)? saved, Fact role,
        string owner, TimeSpan? budget, Stopwatch? clock, CancellationToken token)
    {
        if (saved is not { } original || original.Route.FactId != role.FactId ||
            original.Route.ActionScope is not { } scope) return false;
        var live = await ReadRelatedAsync(original.Route with { RecheckNames = true },
            [role], LookAheadResult.None, ProspectiveDueResult.Empty, MemoryScope.For(owner, false),
            original.Question, original.Activities.Count, int.MaxValue, !scope.CompleteActivities,
            Remaining(budget, clock), token).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        return !(Remaining(budget, clock) <= TimeSpan.Zero) && CurrentOwnedDetail(role, owner, now) &&
            live.Count == original.Activities.Count && original.Activities.All(prior =>
                live.Any(f => SameRankedEvidence(prior, f, owner, now) && RelatedPersonRoute.SameAnswerEvidence(prior, f)));
    }

    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)> ReadPersonActionAsync(
        string question, IReadOnlyList<Fact> ranked, LookAheadResult lookAhead, ProspectiveDueResult due,
        RecallOptions options, MemoryScope scope, int space, Stopwatch? budgetClock,
        Action<Fact, IReadOnlyList<Fact>, RankedRoleCheck?>? capture, CancellationToken cancellationToken = default)
    {
        bool canAdd = space > 0 && ranked.Count < options.MaxFacts;
        bool check = options.VerifyRankedPersonActions && options.MaxRelatedPersonFacts > 0;
        if ((!canAdd && !check) || !scope.HasOwnerFilter || scope.IncludeShared || options.NamesakeFilter ||
            options.NamesakeLineJudge || lookAhead.Ids.Count != 0 || !due.IsEmpty) return ([], []);
        bool direct = check && options.ValidTime == ValidTimeMode.Current && options.MaxPersonDetailFacts > 0;
        // Keep the original ranking in view for the activity check. Removing a
        // disputed role first could hide the reason to check a matching activity.
        bool strict = direct && options.VerifyPersonActionSources;
        var proof = direct && (ranked.Count > 0 || strict) && _longTerm is LongTermMemoryService { RelatedPeople: { } repository }
            ? new RankedRoleCheck(repository, strict) : null;
        // A full page may already contain the answer but lack its role.
        // Only the explicit pair option can exchange another verified
        // activity by that same person for the missing relationship.
        bool pair = strict && proof is not null && options.CompleteRankedPersonPair && space > 0 && options.MaxFacts == 2 &&
            ranked is [var first, var second] && first.Subject == second.Subject &&
            PersonQualifier.FullName(first.Subject) && PersonQualifier.Action(first.Predicate, first.Object) &&
            PersonQualifier.Action(second.Predicate, second.Object);
        var literal = proof is { VerifySources: true } && (canAdd && ranked.Count <= 1 || pair)
            ? LiteralObject.Read(question) : null;
        if (ranked.Count == 1 && literal?.MayComplete(ranked[0]) != true) literal = null;
        // Two answers can fill the page before the relationship ranks.
        // Keep the question for a holder check even when its noun cannot
        // pick a unique hit. It cannot grant permission to add a fact.
        bool competing = pair && literal is { Related: true } && options.IncludeAdditivePersonActions &&
            options.IncludeRelatedActivities && ranked[0].Predicate == ranked[1].Predicate &&
            PersonActionEvidence.MayAnswer(ranked[0].Predicate, literal.Verb);
        if (pair && !competing && literal is not null && (!literal.Related ||
            ranked.Where(f => PersonActionEvidence.MayAnswer(f.Predicate, literal.Verb)).ToArray() is not [var hit] ||
            !literal.Matches(hit))) literal = null;
        var result = await ReadActivityAsync(question, ranked, lookAhead, due, options, scope, space, budgetClock, literal,
            canAdd, check, direct, proof, strict && proof is not null ? Track : direct && capture is not null ? Forward : null,
            cancellationToken).ConfigureAwait(false);
        // A two-slot page cannot hold the role and both of its answers.
        if (competing && proof is { RoleId: not null, HolderHits.Count: 2 }) return ([], [.. ranked]);
        if (proof is not null)
            result = await CheckRankedRolesAsync(proof, question, ranked, result, scope.OwnerId!,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
        if (!strict || proof is null) return result;
        bool asksRole = ranked.Count > 0 && MentionsPersonalRole(question);
        if (asksRole)
        {
            // Look up only remaining hits which the normal route did not
            // already check. A title-cased business need not be a person.
            var checkedIds = proof.RankedActions.Concat(proof.HolderHits).Concat(proof.Activities)
                .Concat(result.Removed).Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
            var candidates = ranked.Where(f => !checkedIds.Contains(f.FactId) && f.FactId != proof.DirectActivityId &&
                PersonQualifier.FullName(f.Subject) && PersonQualifier.Action(f.Predicate, f.Object)).ToArray();
            if (candidates.Length != 0)
            {
                var disputed = await AmbiguousHitsAsync(candidates, proof.Names, scope,
                    Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
                proof.HolderHits = [.. proof.HolderHits, .. disputed];
            }
        }
        if (proof.Additive && literal is not null)
        {
            // The noun can veto a complete set, never select a sibling.
            // Recheck the full route after checking the individual sources.
            // A new intervening turn can break the addition without editing either fact.
            if (ranked.Count != 0 || result.Removed.Length != 0 || result.Added is not [var link, var a, var b] ||
                proof.RoleId != link.FactId || proof.Activities is not [var firstAnswer, var secondAnswer] ||
                a.FactId != firstAnswer.FactId || b.FactId != secondAnswer.FactId ||
                !literal.Matches(a) || !literal.Matches(b)) return ([], []);
            var pending = WatchPersonAnswer([link, a, b], scope.OwnerId!, proof, options.LatencyBudget, budgetClock);
            if ((await pending.RefusedAsync(true, cancellationToken).ConfigureAwait(false)).Length != 0) return ([], []);
            Forward(link, proof.Activities);
            return result;
        }
        var missing = result is { Added.Count: 0, Removed.Length: 0 } && proof.VerifiedRoute is null
            ? proof.MissingRole : null;
        result = await CheckSelectedSourcesAsync(proof, ranked, result, scope.OwnerId!,
            Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
        if (proof.Additive)
        {
            // Either ranked-role review or the final live read can veto
            // just one member. Do not retain its siblings in isolation.
            var group = proof.Activities.Select(f => f.FactId).Append(proof.RoleId!).ToHashSet(StringComparer.Ordinal);
            group.ExceptWith(result.Added.Select(f => f.FactId));
            if (group.Overlaps(result.Removed.Select(f => f.FactId)) ||
                !group.IsSubsetOf(ranked.Select(f => f.FactId)) ||
                proof.ReviewCheck == ReviewedActionCheck.AdditivePair &&
                    (ranked.Concat(result.Added).FirstOrDefault(f => f.FactId == proof.RoleId) is not { } role ||
                     !await RouteStillCurrentAsync(proof.VerifiedRoute, role, scope.OwnerId!, options.LatencyBudget,
                         budgetClock, cancellationToken).ConfigureAwait(false)))
            {
                group.UnionWith(result.Removed.Select(f => f.FactId));
                return ([], ranked.Where(f => group.Contains(f.FactId)).ToArray());
            }
            // Keep the third hit in the live check. If a member of the
            // answer failed that check, the exchange never takes place.
            if (proof.DisplacedActivity is { } other && !result.Removed.Any(f => f.FactId == other.FactId))
                return (result.Added, [.. result.Removed, other]);
            return result;
        }
        if (asksRole && result.Added.Count == 0)
        {
            var unfiled = await UnfiledRoleActionsAsync(question, ranked, result.Removed, proof, scope.OwnerId!,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
            if (unfiled.Length > 0) return ([], [.. result.Removed, .. unfiled]);
            // Never spend a slot taken by a supported hit. The removed
            // activity failed source verification on its own. Check the
            // pair afresh, including the role absent from that first read.
            if (missing is { } pairProof && result.Removed is [var refused] &&
                refused.FactId != pairProof.Hit.FactId &&
                (long)space + ContextBudgetEstimator.EstimateItemChars(refused) >=
                    ContextBudgetEstimator.EstimateItemChars(pairProof.Role))
            {
                proof.Activities = [pairProof.Hit];
                proof.IndependentHits = ranked.Where(f => f.FactId != pairProof.Hit.FactId &&
                    f.FactId != refused.FactId).ToArray();
                proof.VerifiedRoute = (pairProof.Route, pairProof.Question, proof.Activities);
                var pending = WatchPersonAnswer([pairProof.Role, pairProof.Hit], scope.OwnerId!, proof,
                    options.LatencyBudget, budgetClock);
                var veto = await pending.RefusedAsync(true, cancellationToken).ConfigureAwait(false);
                if (veto.Any(f => f.FactId == pairProof.Hit.FactId))
                    return ([], [refused, .. veto.Where(f => f.FactId != pairProof.Role.FactId)]);
                proof.IndependentHits = proof.IndependentHits.ExceptBy(veto.Select(f => f.FactId), f => f.FactId).ToArray();
                Forward(pairProof.Role, proof.Activities);
                return ([pairProof.Role], [refused, .. veto]);
            }
        }
        if (literal is null) return result;
        if (ranked is [var existing])
        {
            if (result.Added is not [var added] || result.Removed.Length != 0 ||
                proof.VerifiedRoute is null || proof.Activities is not [var verified] || !literal.Matches(verified))
                return ([], result.Removed);
            var (role, action) = existing.FactId == proof.RoleId ? (existing, added) : (added, existing);
            if (role.FactId != proof.RoleId || action.FactId != verified.FactId ||
                !RelatedPersonRoute.SameAnswerEvidence(action, verified)) return ([], []);
            Forward(role, [action]);
        }
        else if (pair)
        {
            if (result.Added is not [var link] || proof.RoleId != link.FactId ||
                proof.Activities is not [var live] || !literal.Matches(live) ||
                result.Removed is not [var displaced] || displaced.FactId == live.FactId ||
                ranked.SingleOrDefault(f => f.FactId == live.FactId) is not { } kept)
                return ([], result.Removed);
            Forward(link, [kept]);
        }
        else if (literal.Related)
        {
            if (result.Added is not [var role, var activity] || proof.RoleId != role.FactId ||
                proof.Activities is not [var verified] || verified.FactId != activity.FactId ||
                !literal.Matches(activity)) return ([], []);
            Forward(role, [activity]);
        }
        else if (result.Added is not [var action] || !literal.Matches(action)) return ([], []);
        return result;

        void Forward(Fact role, IReadOnlyList<Fact> activities) => capture?.Invoke(role, activities, proof);

        void Track(Fact role, IReadOnlyList<Fact> activities)
        {
            proof!.RoleId = role.FactId;
            proof.Activities = activities;
            if (literal is null) Forward(role, activities);
        }
    }

    // A role can be missing from the ranked page. The requested verb may
    // also be unknown or differ from another selected activity. Neither
    // permits that activity to bypass its own subject and citation check.
    // This cue can only require verification. It never authorizes a join,
    // a traversal, an addition or a substitution.
    private static bool MentionsPersonalRole(string question)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 512) return false;
        var words = PersonMentions.Tokens(question).ToArray();
        for (int i = 1; i < words.Length; i++)
        {
            if (!IdentityRelationCue.CanDescribeKnownPerson(words[i].Word)) continue;
            if (i >= 3 && words[i - 1].Word == "s" && words[i - 1].Joined && words[i].Joined ||
                i + 3 < words.Length && words[i + 1].Word == "of" && words[i + 1].Joined && words[i + 2].Joined)
                return true;
        }
        return false;
    }

    // The ranker can return just the action. Conversely a complete answer
    // can come entirely from expansion. Check the surviving facts together.
    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)> CheckSelectedSourcesAsync(
        RankedRoleCheck proof, IReadOnlyList<Fact> ranked, (IReadOnlyList<Fact> Added, Fact[] Removed) result, string owner,
        TimeSpan? remaining, CancellationToken cancellationToken)
    {
        var removed = result.Removed.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        var selected = ranked.Where(f => !removed.Contains(f.FactId)).Concat(result.Added).ToArray();
        var roles = proof.RankedRoles.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        if (proof.RoleId is { } role) roles.Add(role);
        var actions = proof.RankedActions.Concat(proof.HolderHits).Concat(proof.Activities).Concat(result.Added)
            .Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        if (proof.DirectActivityId is { } direct) actions.Add(direct);
        var surviving = selected.Select(f => f.FactId).ToHashSet(StringComparer.Ordinal);
        roles.IntersectWith(surviving);
        actions.IntersectWith(surviving);
        actions.ExceptWith(roles);
        if (roles.Count + actions.Count == 0) return result;
        var refused = roles.Concat(actions).ToHashSet(StringComparer.Ordinal);
        if (refused.Count > IRelatedPersonRepository.MaxRankedPersonHits || remaining <= TimeSpan.Zero) return Filter();
        using var expiry = remaining.HasValue ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken) : null;
        if (expiry is not null) expiry.CancelAfter(remaining!.Value);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var read = Observed(proof.Repository.ReadLivePersonHitsAsync([.. roles], [.. actions], owner,
                _clock.GetUtcNow(), proof.ReviewCheck, proof.DirectAction, token));
            var live = (await read.WaitAsync(token).ConfigureAwait(false)).ToDictionary(f => f.FactId, StringComparer.Ordinal);
            token.ThrowIfCancellationRequested();
            var now = _clock.GetUtcNow();
            foreach (var group in selected.GroupBy(f => f.FactId))
                if (live.TryGetValue(group.Key, out var verified) && group.All(f =>
                    SameRankedEvidence(f, verified, owner, now) && RelatedPersonRoute.SameAnswerEvidence(f, verified)))
                    refused.Remove(group.Key);
        }
        catch (OperationCanceledException) when (expiry?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            RelatedOutcome("read_timeout");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RelatedOutcome("read_error");
        }
        return Filter();

        (IReadOnlyList<Fact>, Fact[]) Filter()
        {
            if (refused.Count == 0) return result;
            bool lostRole = proof.RoleId is { } link && refused.Contains(link);
            if (lostRole) refused.UnionWith(proof.Activities.Select(f => f.FactId));
            bool incomplete = lostRole || proof.Activities.Any(f => refused.Contains(f.FactId));
            return (incomplete ? [] : result.Added.Where(f => !refused.Contains(f.FactId)).ToArray(),
                [.. result.Removed, .. ranked.Where(f => refused.Contains(f.FactId) && !removed.Contains(f.FactId))]);
        }
    }

    private async Task<(IReadOnlyList<Fact> Added, Fact[] Removed)> ReadActivityAsync(
        string question, IReadOnlyList<Fact> ranked, LookAheadResult lookAhead, ProspectiveDueResult due,
        RecallOptions options, MemoryScope scope, int space, Stopwatch? budgetClock,
        LiteralObject? literal, bool canAdd, bool check, bool direct, RankedRoleCheck? proof,
        Action<Fact, IReadOnlyList<Fact>>? capture, CancellationToken cancellationToken = default)
    {
        bool includeActivities = options.IncludeRelatedActivities && options.ValidTime == ValidTimeMode.Current;
        var parsed = literal is null ? PersonAction(question, includeActivities, direct, proof?.VerifySources == true)
            : (literal.Subject, literal.Verb);
        if (options.VerifyReviewedPersonActions && proof is { VerifySources: true })
            proof.ReviewCheck = includeActivities && parsed is { Verb: "do" or "does" }
                ? ReviewedActionCheck.GroupRequired : ReviewedActionCheck.Single;
        var directHits = direct && parsed is { } request ? RankedDirectActions(request, ranked) : [];
        bool verifyOnly = false;
        var mentioned = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (direct && directHits.Length == 0 && MentionedActivity(question, ranked, mentioned) is { } mention)
        {
            parsed = mention;
            directHits = RankedDirectActions(mention, ranked);
            verifyOnly = true;
        }
        bool roleCheckOnly = false;
        if (direct && directHits.Length == 0 && ranked.Count >= 2 &&
            (parsed is null || RankedRoleActions(parsed.Value, ranked, null).Length == 0))
        {
            var holders = new HashSet<string>(StringComparer.Ordinal);
            if (MentionedRoleActivity(question, ranked, holders) is { } roleMention)
            {
                parsed = roleMention;
                roleCheckOnly = true;
            }
            else if (holders.Count != 0)
            {
                var disputed = await DisputedHitsAsync(question, holders, ranked, null, scope,
                    Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
                if (disputed.Length > 0) return ([], disputed);
            }
        }
        if (directHits.Length == 0 && !roleCheckOnly && mentioned.Count == 1)
        {
            var entry = mentioned.Single();
            var disputed = await DisputedHitsAsync(question, [entry.Key], ranked, entry.Value, scope,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
            if (disputed.Length > 0) return ([], disputed);
        }
        if (parsed is not { } ask) return ([], []);
        // A different verb may rank above the requested one, even filling
        // the page. Nominate only for a source veto. It cannot answer the
        // question, establish the actor, or inherit the requested verb.
        if (proof is { ReviewCheck: ReviewedActionCheck.Single } && !roleCheckOnly &&
            ask.Verb is not ("do" or "does") && PersonMentions.Key(ask.Subject) is { } named)
            proof.HolderHits = ranked.Where(f => PersonQualifier.FullName(f.Subject) &&
                PersonMentions.Key(f.Subject) == named && !IdentityRelationCue.CanDescribeKnownPerson(f.Predicate) &&
                PersonQualifier.Action(f.Predicate, f.Object) && !PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb))
                .ToArray();
        bool prefer = options.PrioritizeVerifiedPersonAction && direct && !verifyOnly && !roleCheckOnly && space > 0 &&
            ask.Verb is not ("do" or "does") && !ResolveProjectionOptions(options.Projection).AnnotateMatchQuality;
        bool roleGroup = direct && !verifyOnly && ask.Verb is not ("do" or "does") &&
            ranked.Count is >= 2 and <= 64 && options.MaxFacts >= 2 &&
            (ask.Subject.Contains("'s ", StringComparison.Ordinal) ||
             ask.Subject.StartsWith("the ", StringComparison.Ordinal) && ask.Subject.Contains(" of ", StringComparison.Ordinal)) &&
            ranked.Any(role => IdentityRelationCue.CanDescribeKnownPerson(role.Predicate) &&
                ranked.Any(f => f.Subject == role.Object && PersonQualifier.Action(f.Predicate, f.Object) &&
                    !PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb)));
        bool rolePriority = prefer && roleGroup;
        bool priority = prefer && ask.Subject.Split(' ') is { Length: >= 2 and <= 4 } parts &&
            parts.All(w => w.Length >= 2 && w.All(char.IsLetter)) &&
            !(ask.Subject.StartsWith("the ", StringComparison.Ordinal) && ask.Subject.Contains(" of ", StringComparison.Ordinal)) &&
            ranked.Any(f => string.Equals(f.Subject, ask.Subject, StringComparison.OrdinalIgnoreCase) &&
                !PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb) && PersonQualifier.Action(f.Predicate, f.Object));
        bool priorityOnly = !canAdd && directHits.Length == 0 && RankedRoleActions(ask, ranked, null).Length == 0;
        // Search can return only the activities. An absent ranked link
        // must not let a disputed holder bypass the role check, even
        // when there is no space left to fetch an additional fact.
        bool checkHolder = proof is not null && !verifyOnly && HasKnownRole(ask.Subject) &&
            ranked.Any(f => PersonQualifier.FullName(f.Subject) && PersonQualifier.Action(f.Predicate, f.Object));
        if (!priority && !rolePriority && priorityOnly && !checkHolder) return ([], []);
        var canonical = $"what does {ask.Subject} {ask.Verb}";
        var (details, subjects, _, route, names) = await ExpandPersonDetailsAsync([], lookAhead, due, canonical,
            options with { ResolveContestedNames = false }, false, scope, cancellationToken,
            Remaining(options.LatencyBudget, budgetClock), optionalRead: priorityOnly).ConfigureAwait(false);

        if (proof is { VerifySources: true }) proof.Names = names;
        if (verifyOnly && route is not null) return ([], directHits);
        // A changed relationship can remove the route itself. Search may
        // still return the requested activity without the link, even when
        // the page is full. Require its own live proof before retaining it.
        if (checkHolder && proof is { VerifySources: true } && route?.ActionScope is null &&
            _identity?.CheckPriorFacts == true)
            proof.HolderHits = ranked.Where(f => PersonQualifier.FullName(f.Subject) &&
                PersonQualifier.Action(f.Predicate, f.Object) &&
                (ask.Verb is "do" or "does" || PersonActionEvidence.MayAnswer(f.Predicate, ask.Verb))).ToArray();
        if (checkHolder && route is null && names is not null)
        {
            var disputed = await UnrankedRoleConflictsAsync(ask, ranked, details, subjects, names,
                proof!.Repository, scope.OwnerId!, options.MaxPersonDetailFacts,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
            if (disputed.Length != 0) return ([], disputed);
        }
        if (proof is not null && route?.ActionScope is not null) proof.RoleId = route.FactId;
        if (proof is { VerifySources: true } && route?.ActionScope is { } live)
            proof.HolderHits = ranked.Where(f => live.HolderKeys.Contains(MemoryTripleCanonicalizer.CanonicalValue(f.Subject)) &&
                !IdentityRelationCue.CanDescribeKnownPerson(f.Predicate)).ToArray();
        if (options.IncludeAdditivePersonActions && includeActivities && proof is { VerifySources: true } &&
            !verifyOnly && !roleCheckOnly && names is not null &&
            (literal is null || ranked.Count == 0 && options.MaxFacts >= 3 && options.MaxRelatedPersonFacts >= 2 &&
                !options.SuppressLiteralActivitySet &&
                !_projector.Features.Any(feature => feature.IsEnabled(ResolveProjectionOptions(options.Projection)))) &&
            details.Count < options.MaxPersonDetailFacts && subjects.Values.Distinct().Count() == 1 &&
            await ReadAdditiveActionsAsync(ask, route, canonical, details, subjects, names, ranked, lookAhead, due,
                scope, space, options, proof, capture, budgetClock, cancellationToken)
                .ConfigureAwait(false) is { } additive) return additive;
        // A separate introduction can support a ranked exchange only
        // under the same live source checks as the complete activity set.
        bool rankedDeclarations = (priority || rolePriority || options.CompleteRankedPersonPair) &&
            proof is { VerifySources: true } && _identity?.CheckFamilyDeclarations == true;
        if (priority && route is null && names is not null && details.Count < options.MaxPersonDetailFacts &&
            (directHits.Length == 0 || directHits is [var match] &&
                string.Equals(match.Subject, ask.Subject, StringComparison.OrdinalIgnoreCase)))
        {
            var change = await PreferDirectAsync(ask, ranked, details, subjects, names, lookAhead, due, scope, space,
                proof?.ReviewCheck == ReviewedActionCheck.Single, rankedDeclarations,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
            if (change.Removed.Length > 0)
            {
                if (proof is { ReviewCheck: ReviewedActionCheck.Single })
                {
                    if (directHits is [var existing] && change.Removed is [var failed] &&
                        failed.FactId == existing.FactId && proof.HolderHits is [var other] &&
                        subjects.TryGetValue(MemoryTripleCanonicalizer.CanonicalValue(ask.Subject), out var actorId) &&
                        details.Where(f => f.Object == existing.Subject &&
                            IdentityRelationCue.CanDescribeKnownPerson(f.Predicate)).ToArray() is [var link] &&
                        DirectProof(link, ask.Verb, actorId, names, true, rankedDeclarations) is { } directRoute &&
                        await VerifyRankedIntroductionAsync(directRoute, link, existing, other, ask.Subject, proof,
                            scope, options.LatencyBudget, budgetClock, cancellationToken).ConfigureAwait(false))
                        change = ([], [other]);
                    if (directHits is [var requested]) proof.DirectActivityId = requested.FactId;
                    // Keep the final denial check after a successful exchange.
                    // The earlier proof of the whole group can already be stale.
                    if (change.Added is [var added]) proof.DirectAction = (added.FactId, ask.Verb);
                    else if (proof.DirectActivityId is { } kept && !change.Removed.Any(f => f.FactId == kept))
                        proof.DirectAction = (kept, ask.Verb);
                }
                return change;
            }
        }
        if (directHits.Length != 0 && route is null)
        {
            var key = PersonMentions.Key(ask.Subject);
            if (names is not null && !names.Any(p => p.Surfaces.Any(s => PersonMentions.Key(s) == key)))
                return ([], []);
            // Verify in place. Never replace a disputed hit with a different
            // action, spend a new slot or remove another person's fact.
            if (directHits is [var hit] && names is not null &&
                subjects.Values.Distinct(StringComparer.Ordinal).Count() == 1 &&
                subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(hit.Subject)) &&
                details.Count < options.MaxPersonDetailFacts)
            {
                var now = _clock.GetUtcNow();
                var current = details.Where(f => subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(f.Subject))).ToArray();
                if (SinglePersonAction(hit.Subject, ask.Verb, current, scope.OwnerId!, now) is { } supported &&
                    SameRankedEvidence(hit, supported, scope.OwnerId!, now))
                {
                    // This proves the live assignment, but the original user
                    // statement can change in place without changing its ID.
                    if (proof is not null) proof.DirectActivityId = hit.FactId;
                    // A fallback reading can only verify an existing hit. It
                    // still needs the same final denial check as a direct ask.
                    if (proof is { ReviewCheck: ReviewedActionCheck.Single })
                        proof.DirectAction = (hit.FactId, ask.Verb);
                    return ([], []);
                }
            }
            return ([], directHits);
        }

        if (includeActivities && ask.Verb is "do" or "does" && route?.ActionScope is { } evidence)
        {
            // Revalidate the entire set, including any hits already charged
            // to the prompt. A ranked hit alone cannot establish a relationship.
            bool rankedLink = proof?.ReviewCheck == ReviewedActionCheck.GroupRequired &&
                ranked.Any(f => f.FactId == route.FactId);
            if (!canAdd && !rankedLink || options.MaxRelatedPersonFacts < 2 || options.MaxFacts < 3 ||
                ranked.Count - (rankedLink ? 1 : 0) > options.MaxRelatedPersonFacts ||
                details.Count >= options.MaxPersonDetailFacts || subjects.Values.Distinct().Count() != 1)
                return ([], []);
            var role = details.Single(f => f.FactId == route.FactId);
            var now = _clock.GetUtcNow();
            if (details.Any(f => !CurrentOwnedDetail(f, scope.OwnerId!, now) ||
                    PersonActionEvidence.PossibleWithdrawal(f.Predicate)) ||
                ranked.Any(f => f.FactId == role.FactId
                    ? !SameRankedEvidence(f, role, scope.OwnerId!, now)
                    : f.Subject != role.Object || !CurrentOwnedDetail(f, scope.OwnerId!, now) ||
                        PersonActionEvidence.PossibleWithdrawal(f.Predicate))) return ([], []);
            int budget = (int)Math.Min(int.MaxValue, (long)space + ContextBudgetEstimator.EstimateChars(ranked)
                - ContextBudgetEstimator.EstimateItemChars(role));
            int capacity = Math.Min(options.MaxRelatedPersonFacts, options.MaxFacts - 1);
            bool declarations = proof is not null && _identity?.CheckFamilyDeclarations == true;
            var completeRoute = route with
                { ActionScope = evidence with { CompleteActivities = true, AllowFamilyDeclaration = declarations } };
            var verified = await ReadRelatedAsync(completeRoute,
                details, lookAhead, due, scope, canonical, capacity, budget, false,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
            if (verified.Count == 0) return ([], []);
            var group = MissingActivities(role, verified, ranked, scope.OwnerId!, _clock.GetUtcNow(), space, declarations);
            // A complete ranked answer has no missing facts. Require the
            // same live set and ranges before retaining reviewed actions.
            bool complete = rankedLink && ranked.Count == verified.Count + 1 &&
                SelectedPersonAnswer([role, .. verified], ranked, scope.OwnerId!, _clock.GetUtcNow()) is not null;
            if (group.Count != 0 || complete)
            {
                if (proof is not null) proof.VerifiedRoute = (completeRoute, canonical, verified);
                capture?.Invoke(role, verified);
                if (proof is not null) proof.Activities = verified;
                if (proof is { ReviewCheck: ReviewedActionCheck.GroupRequired })
                    proof.ReviewCheck = ReviewedActionCheck.GroupVerified;
            }
            RelatedOutcome(complete ? "verified" : group.Count == 0 ? "none_selected" : "added");
            return (group, []);
        }

        // Verify even when the ordinary search filled the last slot. Only
        // the space already occupied by the proposed action can be used.
        var verify = check ? RankedRoleActions(ask, ranked, subjects) : [];
        if (verify.Length > 1) return ([], verify);
        if (proof?.RoleId is not null) proof.Activities = verify;
        bool missingRole = options.CompleteRankedPersonPair && proof is { VerifySources: true, HolderHits.Count: 2 } &&
            !verifyOnly && !roleCheckOnly && !canAdd && space > 0 && ranked.Count == options.MaxFacts &&
            ranked.Count is >= 2 and <= IRelatedPersonRepository.MaxRankedPersonHits && ask.Verb is not ("do" or "does") &&
            route is { TargetId: not null, PossibleTargets: null } && !ranked.Any(f => f.FactId == route.FactId) &&
            !ResolveProjectionOptions(options.Projection).AnnotateMatchQuality;
        if ((missingRole || roleGroup && (rolePriority || verify.Length == 1)) &&
            route?.ActionScope is { } scopeCheck && subjects.Values.Distinct().Count() == 1 &&
            details.Count < options.MaxPersonDetailFacts)
        {
            var groupScope = rankedDeclarations && (missingRole || rolePriority)
                ? scopeCheck with { AllowFamilyDeclaration = true } : scopeCheck;
            var change = await CheckRoleActivitiesAsync(route, groupScope, canonical, details, ranked, verify.SingleOrDefault(),
                lookAhead, due, scope, space, Remaining(options.LatencyBudget, budgetClock), proof, capture, missingRole, cancellationToken)
                .ConfigureAwait(false);
            if (change.Removed.Length > 0)
            {
                if (missingRole || rolePriority) return change;
                // The verified answer was already ranked. Verification alone
                // leaves every supported hit and its original rank intact.
                if (change.Added.Count == 0) return ([], []);
            }
            if (change.Removed.Length == 0 && !missingRole && !roleCheckOnly &&
                proof is { ReviewCheck: ReviewedActionCheck.Single, HolderHits.Count: 2 } &&
                verify is [var requested] && ranked.Count == 3 &&
                ranked.Where(f => f.FactId == route.FactId).ToArray() is [var link] &&
                details.Any(f => RelatedPersonRoute.SameAnswerEvidence(link, f)) &&
                proof.HolderHits.Where(f => f.FactId != requested.FactId).ToArray() is [var other] &&
                await VerifyRankedIntroductionAsync(route with { ForRankedRole = true }, link, requested, other,
                    canonical, proof, scope, options.LatencyBudget, budgetClock, cancellationToken).ConfigureAwait(false))
            {
                capture?.Invoke(link, [requested]);
                return ([], [other]);
            }
        }
        if (verify.Length == 0 && (roleCheckOnly || !canAdd)) return ([], []);
        IReadOnlyList<Fact> original = ranked;
        if (verify is [var candidate])
        {
            original = ranked.Where(f => f.FactId != candidate.FactId).ToArray();
            space = ContextBudgetEstimator.EstimateItemChars(candidate);
        }
        var result = await CompleteAsync(original, space, verify.Length == 1).ConfigureAwait(false);
        if (verify.Length == 0) return (result, []);
        if (result is [var answer] && SameRankedEvidence(verify[0], answer, scope.OwnerId!, _clock.GetUtcNow()))
            return ([], []);
        return ([], verify);

        async Task<IReadOnlyList<Fact>> CompleteAsync(IReadOnlyList<Fact> original, int space, bool requireRankedRole)
        {
            var now = _clock.GetUtcNow();
            var owner = scope.OwnerId!;
            if (details.Count == 0 ||
                subjects.Values.Distinct(StringComparer.Ordinal).Count() != 1 ||
                details.Any(f => !CurrentOwnedDetail(f, owner, now) || PersonActionEvidence.PossibleWithdrawal(f.Predicate))) return [];
            IReadOnlyList<Fact> evidence = details;
            if (details.Count >= options.MaxPersonDetailFacts)
            {
                // A full page is not proof of uniqueness. Only the single-action
                // route checks all competing claims at both endpoints again.
                if (ranked.Count != 0 || !canAdd || roleCheckOnly || verifyOnly || proof is not { VerifySources: true } ||
                    options.MaxPersonDetailFacts < 2 || options.MaxFacts < 2 || options.IncludeAdditivePersonActions ||
                    ask.Verb is "do" or "does" || literal is not null || names is null ||
                    RequestedRole(ask.Subject) is not { } requested) return [];
                var source = subjects.Values.First();
                if (!PersonMentions.Candidates(canonical, names).SequenceEqual([source])) return [];
                if (route is null)
                {
                    var link = await FindBoundRoleAsync(proof.Repository, source, requested, owner,
                        Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
                    if (link is null || details.Any(f => f.FactId == link.FactId) ||
                        !CurrentOwnedDetail(link, owner, _clock.GetUtcNow())) return [];
                    evidence = [.. details, link];
                    var found = FindRelatedPerson(canonical, source, names, evidence, allowOf: true);
                    if (found?.TargetId is null || found.FactId != link.FactId) return [];
                    route = WithActionScope(found, subjects.Keys, names, options);
                }
                if (route?.ActionScope is null) return [];
                route = route with { RecheckNames = true };
                proof.RoleId = route.FactId;
            }
            bool IsSource(Fact f) => subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(f.Subject));
            if (route is null)
            {
                // A stored display name may itself be "the coach of Jo Patel".
                // It cannot supply the missing relationship by matching literally.
                if (requireRankedRole || ask.Subject.Contains("'s ", StringComparison.Ordinal) ||
                    ask.Subject.StartsWith("the ", StringComparison.Ordinal) && ask.Subject.Contains(" of ", StringComparison.Ordinal) ||
                    original.Any(IsSource) ||
                    !subjects.ContainsKey(MemoryTripleCanonicalizer.CanonicalValue(ask.Subject))) return [];
                var direct = SinglePersonAction(ask.Subject, ask.Verb, details.Where(IsSource).ToArray(), owner, now);
                if (direct is null || ContextBudgetEstimator.EstimateItemChars(direct) > space ||
                    original.Any(f => f.FactId == direct.FactId)) return [];
                if (proof is { ReviewCheck: ReviewedActionCheck.Single })
                    proof.DirectAction = (direct.FactId, ask.Verb);
                return [direct];
            }

            var role = evidence.Single(f => f.FactId == route.FactId);
            if (route.ActionScope?.SubjectKeys is not { Count: > 0 } keys ||
                RequiredActionSlots(original, role, keys, route.Action, owner, now, out var rankedAction) is not { } slots ||
                slots > options.MaxFacts - original.Count) return [];
            bool roleShown = slots == 1 && rankedAction is null;
            if (requireRankedRole && !roleShown) return [];
            int remaining = roleShown ? space : space - ContextBudgetEstimator.EstimateItemChars(role);
            if (remaining < 0) return [];
            // The ranked action is already charged. Limit the verification read
            // to that item's cost. Only the missing role can be added in this case.
            if (rankedAction is not null) remaining = ContextBudgetEstimator.EstimateItemChars(rankedAction);
            // Verify both names during this traversal. A second optional
            // traversal could time out and discard the original ranked hit.
            // Source verification follows, and a judge still triggers a fresh check.
            if (literal is { Related: true } && ranked.Count == 1)
                route = route with { RecheckNames = true };
            var answer = await ReadRelatedAsync(route, evidence, lookAhead, due, scope,
                canonical, 1, remaining, true,
                Remaining(options.LatencyBudget, budgetClock), cancellationToken).ConfigureAwait(false);
            if (answer is not [var detail]) return [];
            var finalNow = _clock.GetUtcNow();
            if (!CurrentOwnedDetail(role, owner, finalNow) || !CurrentOwnedDetail(detail, owner, finalNow)) return [];
            if (proof is not null) proof.VerifiedRoute = (route, canonical, answer);
            if (rankedAction is not null)
            {
                if (!SameRankedEvidence(rankedAction, detail, owner, finalNow)) return [];
                capture?.Invoke(role, [detail]);
                return [role];
            }
            if (original.Any(f => f.FactId == detail.FactId)) return [];
            capture?.Invoke(role, [detail]);
            return roleShown ? [detail] : [role, detail];
        }
    }

    private async Task<Fact?> FindBoundRoleAsync(IRelatedPersonRepository repository, string source, string requested,
        string owner, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        if (remaining <= TimeSpan.Zero) return null;
        using var expiry = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (remaining is { } time) expiry!.CancelAfter(time);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var link = await TimedAsync("memory.recall.bound-role", () =>
                repository.FindBoundRoleAsync(source, requested, owner, _clock.GetUtcNow(), token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return link;
        }
        catch (OperationCanceledException) when (expiry is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning(error, "Reading a relationship outside the person detail page failed.");
            return null;
        }
    }
}
