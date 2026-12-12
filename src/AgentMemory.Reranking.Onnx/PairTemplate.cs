using System.Text.Json;

namespace AgentMemory.Reranking.Onnx;

/// <summary>
/// The pair template a tokenizer.json declares, checked once when the model loads: <see cref="PairEncoding"/> builds
/// <c>[start] question [end] passage [end]</c>, so only a template of that shape is read (BERT's <c>[CLS] A [SEP] B [SEP]</c>,
/// the measured model's <c>&lt;bos&gt; A &lt;eos&gt; B &lt;eos&gt;</c>). Any other (RoBERTa and XLM-R's
/// <c>&lt;s&gt; A &lt;/s&gt;&lt;/s&gt; B &lt;/s&gt;</c>, or none) is refused, since its scores would be wrong without an error.
/// </summary>
internal static class PairTemplate
{
    /// <summary>The passage's token type id the template declares (0 or 1); throws <see cref="NotSupportedException"/> otherwise.</summary>
    internal static int PassageTypeId(string tokenizerJsonPath)
    {
        var bytes = File.ReadAllBytes(tokenizerJsonPath);
        var reader = new Utf8JsonReader(bytes);
        reader.Read();
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            reader.Read();
            if (name != "post_processor")
            {
                reader.Skip();
                continue;
            }
            using var document = JsonDocument.ParseValue(ref reader);
            return Of(document.RootElement)
                ?? throw new NotSupportedException(
                    $"The tokenizer's pair template ({Describe(document.RootElement)}) is not [start] A [end] B [end]; this scorer would read its pairs wrongly.");
        }
        throw new NotSupportedException("The tokenizer declares no pair template (post_processor); this scorer needs [start] A [end] B [end].");
    }

    private static int? Of(JsonElement processor)
    {
        if (processor.ValueKind != JsonValueKind.Object || !processor.TryGetProperty("type", out var type)) return null;
        switch (type.GetString())
        {
            case "BertProcessing":
                return 1;
            case "Sequence" when processor.TryGetProperty("processors", out var list) && list.ValueKind == JsonValueKind.Array:
                var found = list.EnumerateArray().Select(Of).Where(t => t is not null).ToList();
                return found.Count == 1 ? found[0] : null;
            case "TemplateProcessing" when processor.TryGetProperty("pair", out var pair) && pair.ValueKind == JsonValueKind.Array:
                var parts = pair.EnumerateArray().ToList();
                if (parts.Count != 5) return null;
                string? Special(JsonElement e) => e.TryGetProperty("SpecialToken", out var s) ? s.GetProperty("id").GetString() : null;
                (string? Id, int Type)? Sequence(JsonElement e) => e.TryGetProperty("Sequence", out var s)
                    ? (s.GetProperty("id").GetString(), s.TryGetProperty("type_id", out var t) ? t.GetInt32() : 0)
                    : null;
                var a = Sequence(parts[1]);
                var b = Sequence(parts[3]);
                var end = Special(parts[2]);
                return Special(parts[0]) is not null && end is not null && end == Special(parts[4])
                    && a is { Id: "A", Type: 0 } && b is { Id: "B", Type: 0 or 1 }
                    ? b.Value.Type
                    : null;
            default:
                return null;
        }
    }

    private static string Describe(JsonElement processor) =>
        processor.ValueKind == JsonValueKind.Object && processor.TryGetProperty("type", out var type) ? type.GetString() ?? "unnamed" : "none";
}
