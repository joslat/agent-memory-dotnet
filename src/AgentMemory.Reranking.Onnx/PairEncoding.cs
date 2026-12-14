namespace AgentMemory.Reranking.Onnx;

/// <summary>
/// How one question and passage pair becomes the model's input, from each side encoded alone with the tokenizer's
/// special tokens: <c>[start] question [end] passage [end]</c>, the pair template of BERT-style cross-encoders
/// (<c>[CLS] A [SEP] B [SEP]</c>) and of the measured model (<c>&lt;bos&gt; A &lt;eos&gt; B &lt;eos&gt;</c>). Pure.
/// </summary>
internal static class PairEncoding
{
    /// <summary>
    /// The pair's token ids and the index where the passage starts. Over <paramref name="maxLength"/>, tokens leave from the
    /// end of the longer side first (the passage on a tie), never the special tokens.
    /// </summary>
    internal static (long[] Ids, int SecondStart) Pair(IReadOnlyList<long> question, IReadOnlyList<long> passage, int maxLength)
    {
        if (question.Count < 2 || passage.Count < 2)
            throw new ArgumentException("Each side must carry the tokenizer's start and end tokens.");
        var start = question[0];
        var end = question[^1];
        var q = question.Skip(1).Take(question.Count - 2).ToList();
        var p = passage.Skip(1).Take(passage.Count - 2).ToList();
        var room = Math.Max(0, maxLength - 3);
        while (q.Count + p.Count > room)
        {
            if (q.Count > p.Count) q.RemoveAt(q.Count - 1);
            else p.RemoveAt(p.Count - 1);
        }
        var ids = new List<long>(q.Count + p.Count + 3) { start };
        ids.AddRange(q);
        ids.Add(end);
        var secondStart = ids.Count;
        ids.AddRange(p);
        ids.Add(passage[^1]);
        return (ids.ToArray(), secondStart);
    }
}
