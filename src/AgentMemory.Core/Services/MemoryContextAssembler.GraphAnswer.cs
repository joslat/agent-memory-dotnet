using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Memory;
using AgentMemory.Core.Services.Budgeting;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    // RecallOptions.AnswerFromGraphAnchor: the named person, at most one relationship hop, and that person's live claims
    // that share a content word with the question. Each read is bounded; anything unclear or unreadable adds nothing.
    private async Task<IReadOnlyList<Fact>> AnchoredAnswerAsync(string question, RecallOptions options, MemoryScope scope,
        long space, TimeSpan? remaining, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(question) || question.Length > 512 || options.MaxFacts <= 0 || space <= 0 ||
            !scope.HasOwnerFilter || scope.IncludeShared || options.ValidTime != ValidTimeMode.Current ||
            options.MaxPersonDetailFacts is <= 0 or > 64 || _messages is not IWithdrawnStatementRepository guard ||
            remaining is { } left && left <= TimeSpan.Zero) return [];
        using var expiry = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (remaining is { } time) expiry!.CancelAfter(time);
        var token = expiry?.Token ?? cancellationToken;
        try
        {
            var page = await TimedAsync("memory.recall.person-names", () => _longTerm.GetPersonNamesPageAsync(
                PersonMentions.MaxPeopleRead, scope, token)).ConfigureAwait(false);
            if (page.BoundReached || page.People.Any(person => !person.Complete)) return [];
            var known = page.People.Select(person => new PersonMentions.Person(person.EntityId, person.Surfaces)).ToArray();
            var candidates = PersonMentions.Candidates(question, known);
            if (candidates.Count == 0) return [];
            var named = await TimedAsync("memory.recall.graph-answer", () => _longTerm.GetNamedPersonDetailsAsync(
                candidates, [], options.MaxPersonDetailFacts, scope, token)).ConfigureAwait(false);
            // Several confirmed people: only the one the question asks through can anchor it.
            var asked = named.NamedIds.Select(id => (Id: id, Spellings: PersonMentions.OwnSpellings(known, id)))
                .Select(p => (p.Id, p.Spellings, Hop: GraphAnswer.Hop(question, p.Spellings))).ToArray();
            var anchor = asked is [var only] ? only : asked.Where(p => p.Hop.Requested).ToArray() is [var through] ? through : default;
            if (anchor.Id is null || anchor.Spellings.Count == 0) return [];

            Fact? relation = null;
            IReadOnlyList<string> spellings = anchor.Spellings;
            IReadOnlyList<Fact> claims = named.Facts;
            var excluded = new List<string>(anchor.Spellings);
            if (anchor.Hop.Requested)
            {
                if (anchor.Hop.Word is not { } word ||
                    GraphAnswer.Relations(named.Facts, anchor.Spellings, word) is not [var link] ||
                    known.Where(p => p.Surfaces.Contains(link.Object, StringComparer.OrdinalIgnoreCase)).ToArray()
                        is not [var holder] || holder.Id == anchor.Id) return [];
                var target = await TimedAsync("memory.recall.graph-answer", () => _longTerm.GetNamedPersonDetailsAsync(
                    [holder.Id], [], options.MaxPersonDetailFacts, scope, token)).ConfigureAwait(false);
                if (target.NamedIds is not [var confirmed] || confirmed != holder.Id) return [];
                relation = link;
                spellings = PersonMentions.OwnSpellings(known, holder.Id);
                claims = target.Facts.Where(f => f.FactId != link.FactId).ToArray();
                excluded.AddRange(spellings);
                excluded.Add(word);
            }
            var picked = GraphAnswer.Select(question, claims, spellings, excluded, options.MaxFacts - (relation is null ? 0 : 1));
            if (picked.Count == 0) return [];
            IReadOnlyList<Fact> answer = relation is null ? picked : [relation, .. picked];
            var contested = await TimedAsync("memory.recall.graph-answer", () => guard.ReadContestedFactsAsync(
                answer.Select(f => f.FactId).ToArray(), scope.OwnerId!, remaining, token)).ConfigureAwait(false);
            if (contested is null || relation is not null && contested.Contains(relation.FactId)) return [];
            answer = answer.Where(f => !contested.Contains(f.FactId)).ToArray();
            if (answer.Count == (relation is null ? 0 : 1)) return [];
            return ContextBudgetEstimator.EstimateChars(answer) <= space ? answer : [];
        }
        catch (OperationCanceledException) when (expiry is { IsCancellationRequested: true } && !cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning("Graph answer failed ({ErrorType}).", error.GetType().Name);
            return [];
        }
    }
}
