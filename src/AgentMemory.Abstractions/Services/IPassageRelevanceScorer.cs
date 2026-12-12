namespace AgentMemory.Abstractions.Services;

/// <summary>
/// Scores how well each passage answers a question, read together (a cross-encoder): what
/// <see cref="Options.RecallOptions.FactRerankPool"/> uses to choose the recalled facts from a deeper pool
/// (AREAS-P3-RERANK).
/// </summary>
/// <remarks>
/// <para>
/// A vector search compares the question's embedding with each fact's, one side at a time. A cross-encoder reads the
/// question and the fact as one input, so it can tell "what did Ana's sister bring?" from a fact that only shares the
/// words. Development data, not a claim: on a replay of 168 stored questions with the namesake line judge on, questions
/// passed 109 to 119; without the judge the reranked facts measured worse.
/// </para>
/// <para>
/// The core ships no implementation and takes no model dependency; the optional <c>AgentMemory.Reranking.Onnx</c>
/// package runs one on the CPU. Implementations must be safe to call concurrently. A scorer that throws must not fail
/// the recall: the assembler then keeps the vector search's own order.
/// </para>
/// </remarks>
public interface IPassageRelevanceScorer
{
    /// <summary>
    /// One score a passage, in the order given; higher means more relevant to <paramref name="question"/>. Scores are
    /// comparable within one call only.
    /// </summary>
    /// <param name="question">The question, as the caller asked it.</param>
    /// <param name="passages">The passages to score; may be empty.</param>
    /// <param name="cancellationToken">Cancels the scoring.</param>
    Task<IReadOnlyList<float>> ScoreAsync(string question, IReadOnlyList<string> passages, CancellationToken cancellationToken = default);
}
