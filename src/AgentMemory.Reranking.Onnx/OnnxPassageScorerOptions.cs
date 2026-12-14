namespace AgentMemory.Reranking.Onnx;

/// <summary>Where the exported cross-encoder is and how it reads (AREAS-P3-RERANK).</summary>
public sealed class OnnxPassageScorerOptions
{
    /// <summary>
    /// A directory holding <c>model.onnx</c> (inputs <c>input_ids</c> and <c>attention_mask</c>, optionally
    /// <c>token_type_ids</c>; output logits, one row a pair) and the model's Hugging Face <c>tokenizer.json</c>. The measured
    /// model is <c>hindsight-ai/hs-rerank-1</c> (MIT), exported to ONNX; see docs/configuration/memory-options.md.
    /// </summary>
    public string ModelDirectory { get; set; } = "";

    /// <summary>The most tokens a question and passage pair is read in; longer pairs lose tokens from the longer side.</summary>
    public int MaxLength { get; set; } = 256;

    /// <summary>ONNX Runtime's threads for one scoring call; 0 leaves its default.</summary>
    public int IntraOpThreads { get; set; }
}
