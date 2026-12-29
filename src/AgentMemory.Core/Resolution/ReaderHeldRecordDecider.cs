using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AgentMemory.Abstractions.Options;
using AgentMemory.Abstractions.Services;

namespace AgentMemory.Core.Resolution;

/// <summary>
/// The reader as the held-record pass's decider: one request per record, as the offline tool that measured it
/// (<c>session_end_place.py</c>) sends it: the whole session of the record and an excerpt of two messages either side of each
/// candidate's first mention, every message numbered, each candidate named only by that message's number. The reader answers
/// a number, "none" or "cannot tell", with "sure" or "unsure"; only a sure pick of a listed number is a pick.
/// </summary>
internal sealed class ReaderHeldRecordDecider : IHeldRecordDecider
{
    // The reply is a short JSON object; the measured tool asked for 4,000 tokens.
    private const int OutputTokens = 4_000;

    /// <summary>The measured tool's system text, verbatim.</summary>
    internal const string SystemInstructions =
        "You are given parts of a person's conversation history with their assistant: one whole session, and short excerpts "
        + "around the first mention of each candidate, every message numbered. Some names are shared by two or more different people "
        + "or things. A name is used in one message; decide which of the listed candidates it refers to. Each candidate is named only "
        + "by the number of the message where it is first mentioned. Use everything the conversation says (who they are to the "
        + "person, places, roles, people around them, what happens before and after). If it is none of the candidates (someone or "
        + "something else), answer \"none\". If the conversation does not let a careful reader decide, answer \"cannot tell\". "
        + "Reply as JSON: {\"answers\": [{\"id\": \"<item id>\", \"pick\": \"<candidate message number>\" or \"none\" or "
        + "\"cannot tell\", \"confidence\": \"sure\" or \"unsure\"}]}.";

    // Relaxed escaping keeps non-ASCII text as it is, as the tool's ensure_ascii=False does. The separators differ from Python's
    // json.dumps (no spaces here): a replay of the tool's recorded replies does not match these bytes.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IIdentityAdjudicator _reader;
    private readonly HeldRecordPassOptions _options;
    private readonly TimeSpan _timeout;
    private readonly Microsoft.Extensions.AI.ReasoningEffort? _effort;
    private readonly TimeProvider _clock;

    public ReaderHeldRecordDecider(IIdentityAdjudicator reader, IdentityConfiguration configuration, TimeProvider clock)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        ArgumentNullException.ThrowIfNull(configuration);
        _options = configuration.HeldRecordPass;
        _timeout = configuration.HeldRecordPassTimeout > TimeSpan.Zero ? configuration.HeldRecordPassTimeout : configuration.AdjudicationTimeout;
        IdentityConfiguration.TryEffort(_options.ReasoningEffort, out _effort);
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<HeldRecordDecision> DecideAsync(HeldRecordCase heldCase, CancellationToken cancellationToken)
    {
        var item = new
        {
            id = "R" + heldCase.AskIndex.ToString(System.Globalization.CultureInfo.InvariantCulture),
            message = heldCase.MessageNumber,
            name = heldCase.Record.Said,
            candidates = heldCase.Candidates.Select(c => c.FirstMention.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
        };
        var conversation = BuildConversation(heldCase.Messages, heldCase.SessionNumber, heldCase.Candidates.Select(c => c.FirstMention).ToArray());
        var user = JsonSerializer.Serialize(new { conversation, items = new[] { item } }, Json);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SystemInstructions + "\n" + user))).ToLowerInvariant()[..12];
        var label = string.IsNullOrWhiteSpace(_options.ReaderModelId) ? "reader model unknown" : "reader " + _options.ReaderModelId;

        string? reply;
        try
        {
            reply = await _reader.GetDecisionAsync(new IdentityAdjudicationRequest
            {
                SystemInstructions = SystemInstructions, DataJson = user, MaxOutputTokens = OutputTokens, VerdictReply = true,
                ReasoningEffort = _effort,
            }, cancellationToken).WaitAsync(_timeout, _clock, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (TimeoutException) { return Failed($"{label}; timed out; request {hash}"); }
        catch (Exception) { return Failed($"{label}; unavailable; request {hash}"); }

        var answer = ParseAnswer(reply);
        if (answer is null) return Failed($"{label}; malformed reply; request {hash}");
        var (pick, confidence) = answer.Value;
        var sure = confidence == "sure";
        if (pick.Contains("cannot", StringComparison.Ordinal)) return new(null, HeldRecordOutcomes.CannotTell, null, $"{label}; cannot tell; request {hash}");
        if (pick == "none") return new(null, HeldRecordOutcomes.None, null, $"{label}; none; request {hash}");
        var listed = heldCase.Candidates.FirstOrDefault(c => c.FirstMention.ToString(System.Globalization.CultureInfo.InvariantCulture) == pick);
        if (listed is null) return new(null, HeldRecordOutcomes.OffList, null, $"{label}; off the list; request {hash}");
        var said = sure ? "sure" : "unsure";
        // Unsure keeps the reader's leaning pick: the pass never links on it, and the whole record (design 44) keeps it on the record.
        if (_options.SurePicksOnly && !sure) return new(listed.EntityId, HeldRecordOutcomes.Unsure, 0.5, $"{label}; unsure; request {hash}");
        return new(listed.EntityId, HeldRecordOutcomes.Pick, sure ? 1.0 : 0.5, $"{label}; {said}; request {hash}");
    }

    private static HeldRecordDecision Failed(string reason) => new(null, HeldRecordOutcomes.ReaderFailed, null, reason);

    /// <summary>
    /// The tool's view: for each candidate "Excerpt around message {a} (session {s}, {date}):" and its messages from a-2 to a+2
    /// (clamped to the history), then "Session {n} ({date}), whole:" and every message of the record's session, each as
    /// "[k] text"; lines joined by newlines.
    /// </summary>
    internal static string BuildConversation(IReadOnlyList<HeldRecordMessage> messages, int sessionNumber, IReadOnlyList<int> candidateFirstMentions)
    {
        var lines = new List<string>();
        foreach (var at in candidateFirstMentions)
        {
            var anchor = messages[at - 1];
            lines.Add($"Excerpt around message {at} (session {anchor.SessionNumber}, {anchor.SessionDate}):");
            for (var k = Math.Max(1, at - 2); k <= Math.Min(messages.Count, at + 2); k++) lines.Add($"[{k}] {messages[k - 1].Text}");
        }
        var own = messages.Where(message => message.SessionNumber == sessionNumber).ToArray();
        lines.Add($"Session {sessionNumber} ({own.FirstOrDefault()?.SessionDate}), whole:");
        lines.AddRange(own.Select(message => $"[{message.Number}] {message.Text}"));
        return string.Join("\n", lines);
    }

    /// <summary>
    /// The tool's parse: the text from the first '{' to the last '}', as JSON; of every element of "answers" that is an object the
    /// last wins (the id is not checked). Pick: trimmed, case-folded, with leading '[' and trailing ']' removed; confidence:
    /// trimmed, case-folded. Null when the reply is not that (nothing was answered).
    /// </summary>
    internal static (string Pick, string Confidence)? ParseAnswer(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;
        var start = reply.IndexOf('{');
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var document = JsonDocument.Parse(reply[start..(end + 1)]);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Array) return null;
            (string Pick, string Confidence)? last = null;
            foreach (var answer in answers.EnumerateArray())
            {
                if (answer.ValueKind != JsonValueKind.Object) continue;
                last = (Fold(answer, "pick").TrimStart('[').TrimEnd(']'), Fold(answer, "confidence"));
            }
            return last;
        }
        catch (JsonException) { return null; }
    }

    private static string Fold(JsonElement answer, string property)
    {
        if (!answer.TryGetProperty(property, out var value)) return "";
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => "",
        };
        return text.Trim().ToLowerInvariant();
    }
}
