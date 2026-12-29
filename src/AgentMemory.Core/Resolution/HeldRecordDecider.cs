using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Core.Resolution;

/// <summary>One stored message as the held-record pass numbers it: all of the owner's messages by time then id, from 1.</summary>
/// <param name="Number">Its place in that order, from 1.</param>
/// <param name="MessageId">Its stored id.</param>
/// <param name="SessionNumber">Its session's place among the owner's sessions, ordered by their first message, from 1.</param>
/// <param name="SessionDate">The date (yyyy-MM-dd, UTC) of its session's first message.</param>
/// <param name="Text">What was said.</param>
internal sealed record HeldRecordMessage(int Number, string MessageId, int SessionNumber, string SessionDate, string Text);

/// <summary>A stored candidate for a held record: what the store knows about when and how often it was mentioned before the record.</summary>
/// <param name="EntityId">The entity.</param>
/// <param name="Name">Its stored name.</param>
/// <param name="Type">Its type.</param>
/// <param name="FirstMention">The number of the earliest message it is evidenced in (always before the record's message).</param>
/// <param name="LastMentionBefore">The number of the latest message before the record's message that it is evidenced in.</param>
/// <param name="MentionCountBefore">How many messages before the record's message it is evidenced in.</param>
/// <param name="MentionedEarlierInSession">Whether it is evidenced in a message of the record's own session before the record's message.</param>
internal sealed record HeldRecordCandidate(string EntityId, string Name, string Type, int FirstMention, int LastMentionBefore,
    int MentionCountBefore, bool MentionedEarlierInSession);

/// <summary>One held record put to a decider.</summary>
/// <param name="Record">The record: the said name, its type and facts.</param>
/// <param name="MessageNumber">The number of the message the name was said in.</param>
/// <param name="SessionNumber">The record's session's number.</param>
/// <param name="SessionDate">The record's session's date (yyyy-MM-dd).</param>
/// <param name="Candidates">The filtered candidates, in the record's order (at least <c>MinCandidates</c>).</param>
/// <param name="Messages">Every message of the owner, numbered.</param>
/// <param name="AskIndex">How many records this run has put to the decider, this one included, from 1.</param>
internal sealed record HeldRecordCase(UnresolvedMention Record, int MessageNumber, int SessionNumber, string SessionDate,
    IReadOnlyList<HeldRecordCandidate> Candidates, IReadOnlyList<HeldRecordMessage> Messages, int AskIndex)
{
    /// <summary>The messages of the record's own session.</summary>
    public IEnumerable<HeldRecordMessage> SessionMessages => Messages.Where(message => message.SessionNumber == SessionNumber);
}

/// <summary>The outcome codes of a decider, counted by the pass.</summary>
internal static class HeldRecordOutcomes
{
    public const string Pick = "pick";
    public const string None = "none";
    public const string CannotTell = "cannot_tell";
    public const string Unsure = "unsure";
    public const string OffList = "off_list";
    public const string ReaderFailed = "reader_failed";
}

/// <summary>A decider's answer for one record.</summary>
/// <param name="PickEntityId">The entity picked (one of the case's candidates), or null.</param>
/// <param name="Outcome">One of <see cref="HeldRecordOutcomes"/>; anything else counts as "none".</param>
/// <param name="Confidence">How sure the decider is, 0 to 1, or null when it does not say.</param>
/// <param name="Reason">Why, in a short line: written into the review reason of a link.</param>
internal sealed record HeldRecordDecision(string? PickEntityId, string Outcome, double? Confidence, string Reason);

/// <summary>The decision step of the held-record pass: which candidate, if any, a held record refers to.</summary>
internal interface IHeldRecordDecider
{
    /// <summary>Decides one record. Cancellation propagates; anything else it cannot do is an outcome, not an exception.</summary>
    Task<HeldRecordDecision> DecideAsync(HeldRecordCase heldCase, CancellationToken cancellationToken);
}
