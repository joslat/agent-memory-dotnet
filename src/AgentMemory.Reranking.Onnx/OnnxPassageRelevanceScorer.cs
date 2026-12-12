using AgentMemory.Abstractions.Services;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Tokenizers.DotNet;

namespace AgentMemory.Reranking.Onnx;

/// <summary>
/// AREAS-P3-RERANK: a cross-encoder on the CPU. Each passage is read with the question as one input by an exported model
/// (ONNX Runtime) and the model's own Hugging Face tokenizer (Tokenizers.DotNet), all passages of a call in one batch.
/// Measured with <c>hindsight-ai/hs-rerank-1</c>: the same top 10 as the model in PyTorch in 168 of 168 stored recall
/// pools, the same token ids in 7,057 of 7,057 pairs, a median 241 ms for 50 facts on a laptop CPU.
/// </summary>
/// <remarks>The model and tokenizer load on the first call. Safe to call concurrently.</remarks>
public sealed class OnnxPassageRelevanceScorer : IPassageRelevanceScorer, IDisposable
{
    private readonly OnnxPassageScorerOptions _options;
    private readonly Lazy<(InferenceSession Session, Tokenizer Tokenizer, bool TypeIds)> _model;
    private readonly object _tokenizerLock = new();

    /// <summary>Creates the scorer; nothing is read until the first call.</summary>
    public OnnxPassageRelevanceScorer(IOptions<OnnxPassageScorerOptions> options)
    {
        _options = options.Value;
        _model = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    private (InferenceSession, Tokenizer, bool) Load()
    {
        var dir = _options.ModelDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !File.Exists(Path.Combine(dir, "model.onnx")) || !File.Exists(Path.Combine(dir, "tokenizer.json")))
            throw new InvalidOperationException(
                $"OnnxPassageScorerOptions.ModelDirectory must hold model.onnx and tokenizer.json (was '{dir}').");
        var sessionOptions = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        if (_options.IntraOpThreads > 0) sessionOptions.IntraOpNumThreads = _options.IntraOpThreads;
        var session = new InferenceSession(Path.Combine(dir, "model.onnx"), sessionOptions);
        var tokenizer = new Tokenizer(vocabPath: Path.Combine(dir, "tokenizer.json"));
        return (session, tokenizer, session.InputMetadata.ContainsKey("token_type_ids"));
    }

    /// <inheritdoc />
    /// <remarks>
    /// The model runs off the caller's thread, and a cancelled token stops it inside ONNX Runtime
    /// (<see cref="RunOptions.Terminate"/>), so recall's latency budget can end a slow call.
    /// </remarks>
    public Task<IReadOnlyList<float>> ScoreAsync(string question, IReadOnlyList<string> passages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(passages);
        if (passages.Count == 0) return Task.FromResult<IReadOnlyList<float>>([]);
        return Task.Run(() => Score(question, passages, cancellationToken), cancellationToken);
    }

    private IReadOnlyList<float> Score(string question, IReadOnlyList<string> passages, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (session, tokenizer, typeIds) = _model.Value;

        long[] Encode(string text)
        {
            lock (_tokenizerLock) return tokenizer.Encode(text).Select(id => (long)id).ToArray();
        }

        var q = Encode(question);
        var pairs = passages.Select(p => PairEncoding.Pair(q, Encode(p ?? ""), _options.MaxLength)).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        var length = pairs.Max(p => p.Ids.Length);
        var ids = new DenseTensor<long>([pairs.Length, length]);
        var mask = new DenseTensor<long>([pairs.Length, length]);
        var types = typeIds ? new DenseTensor<long>([pairs.Length, length]) : null;
        for (var i = 0; i < pairs.Length; i++)
            for (var j = 0; j < pairs[i].Ids.Length; j++)
            {
                ids[i, j] = pairs[i].Ids[j];
                mask[i, j] = 1;
                if (types is not null && j >= pairs[i].SecondStart) types[i, j] = 1;
            }
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", ids),
            NamedOnnxValue.CreateFromTensor("attention_mask", mask),
        };
        if (types is not null) inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", types));
        using var runOptions = new RunOptions();
        using var stop = cancellationToken.Register(() => runOptions.Terminate = true);
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results;
        try
        {
            results = session.Run(inputs, session.OutputNames, runOptions);
        }
        catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
        using var _ = results;
        var logits = results[0].AsTensor<float>();
        var positive = logits.Dimensions.Length > 1 && logits.Dimensions[1] > 1 ? logits.Dimensions[1] - 1 : 0;
        var scores = new float[pairs.Length];
        for (var i = 0; i < pairs.Length; i++)
            scores[i] = logits.Dimensions.Length > 1 ? logits[i, positive] : logits[i];
        return scores;
    }

    /// <summary>Releases the model, when it was loaded.</summary>
    public void Dispose()
    {
        if (_model.IsValueCreated) _model.Value.Session.Dispose();
    }
}
