using System.Text.Json;
using AgentMemory.Abstractions.Domain;
using AgentMemory.Abstractions.Repositories;
using AgentMemory.Core.Extraction;
using AgentMemory.Core.Security;
using Microsoft.Extensions.Logging;

namespace AgentMemory.Core.Services;

internal sealed partial class MemoryContextAssembler
{
    private async Task<(IReadOnlyList<Message> Recent, IReadOnlyList<Message> Relevant)> OmitWithdrawnAsync(
        IReadOnlyList<Message> recent, IReadOnlyList<Message> relevant, string ownerId, DateTimeOffset nowUtc,
        TimeSpan? remaining, CancellationToken cancellationToken)
    {
        if (_messages is not IWithdrawnStatementRepository repository || remaining <= TimeSpan.Zero)
            return (recent, relevant);

        var groups = recent.Concat(relevant).GroupBy(m => m.MessageId, StringComparer.Ordinal).Take(33).ToArray();
        if (groups.Length is 0 or > 32) return (recent, relevant);
        var page = groups.Where(g => g.All(m => m.Role == "user" && m.InvalidatedAtUtc is null &&
                m.ToolCallIds.Count == 0 && m.Content.Length is > 0 and <= 4096 &&
                m.Content == g.First().Content && m.ConversationId == g.First().ConversationId &&
                m.SessionId == g.First().SessionId && m.TimestampUtc == g.First().TimestampUtc))
            .Select(g => g.First()).ToArray();
        if (page.Length == 0) return (recent, relevant);

        using var deadline = remaining is null ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (remaining is { } time) deadline!.CancelAfter(time);
        var token = deadline?.Token ?? cancellationToken;
        IReadOnlyList<WithdrawnStatement> evidence;
        try
        {
            evidence = await Observed(TimedAsync("memory.recall.withdrawn-statements",
                () => repository.ReadWithdrawnStatementsAsync(page, ownerId, nowUtc, remaining, token)))
                .WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (deadline?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            return (recent, relevant);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _logger.LogWarning("Withdrawal check failed ({ErrorType}). Keeping original messages.", error.GetType().Name);
            return (recent, relevant);
        }

        if (evidence.Count is 0 or > 32) return (recent, relevant);
        var excerpts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var m in page)
        {
            var claims = evidence.Where(e => e.MessageId == m.MessageId).ToArray();
            if (claims is [var claim] && StatementExcerpt(m.Content, claim) is { } text)
                excerpts.Add(m.MessageId, text);
        }
        if (excerpts.Count == 0) return (recent, relevant);
        Message Copy(Message m) => excerpts.TryGetValue(m.MessageId, out var text)
            ? m with { Content = text, Embedding = null } : m;
        return (recent.Select(Copy).ToArray(), relevant.Select(Copy).ToArray());
    }

    // Only elide one literal, self-contained assertion. Never reconstruct a quote from fact fields.
    internal static string? StatementExcerpt(string text, WithdrawnStatement claim)
    {
        static bool Plain(string part) => !string.IsNullOrWhiteSpace(part) && part.Trim() == part &&
            part.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-');
        if (claim.Metadata.ContainsKey("subject_surface") || claim.Metadata.ContainsKey("object_surface") ||
            !Plain(claim.Subject) || !Plain(claim.Predicate) || !Plain(claim.Object) ||
            text.IndexOfAny(['"', '“', '”', '‘', '’', '\'', '`']) >= 0 || InstructionLikeContentDetector.IsMatch(text))
            return null;
        var sentence = $"{claim.Subject} {claim.Predicate} {claim.Object}";
        var start = text.IndexOf(sentence, StringComparison.Ordinal);
        if (start < 0 || start != text.LastIndexOf(sentence, StringComparison.OrdinalIgnoreCase) ||
            start != text.IndexOf(sentence, StringComparison.OrdinalIgnoreCase)) return null;
        var prefix = text.AsSpan(0, start).TrimEnd();
        if (!prefix.IsEmpty && (prefix.Length == start || prefix[^1] is not ('.' or '!' or '?'))) return null;
        if (!prefix.IsEmpty && prefix[^1] == '.')
        {
            // A title or initial immediately before a name can belong to the same sentence.
            var word = prefix[(prefix.LastIndexOf(' ') + 1)..^1];
            if (word.Length <= 3 || word.Contains('.') || char.IsUpper(word[0])) return null;
        }
        var end = start + sentence.Length;
        if (end == text.Length || text[end] is not ('.' or '!')) return null;
        var stop = end + 1;
        if (stop < text.Length && !char.IsWhiteSpace(text[stop])) return null;
        // Keep the antecedent when the remaining words may need it.
        foreach (var word in text[stop..].Split([' ', '\t', '\r', '\n', ',', '.', '!', '?', ':', ';'], StringSplitOptions.RemoveEmptyEntries))
            if (word.ToLowerInvariant() is "he" or "him" or "his" or "she" or "her" or "hers" or "it" or "its" or
                "they" or "their" or "theirs" or "them" or "those" or "this" or "these" or "that" or "there")
                return null;

        // A writer may have grounded the fact in a different part of this turn.
        static int? Offset(object? value) => value switch
        {
            int n => n,
            JsonElement { ValueKind: JsonValueKind.Number } j when j.TryGetInt32(out var n) => n,
            _ => null
        };
        var hasStart = claim.Metadata.TryGetValue(SourceQuoteMetadata.StartKey, out var from);
        var hasEnd = claim.Metadata.TryGetValue(SourceQuoteMetadata.EndKey, out var to);
        if ((hasStart || hasEnd) && (Offset(from) != start || (Offset(to) != end && Offset(to) != stop))) return null;
        return text[..start] + "[…]" + text[stop..];
    }
}
