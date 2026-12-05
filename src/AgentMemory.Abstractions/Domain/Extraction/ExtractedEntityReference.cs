namespace AgentMemory.Abstractions.Domain;

/// <summary>
/// An untrusted claim, made by a store-aware writer, that a mention names a stored entity the writer was shown in the
/// same call. It is model output, not identity proof: only evidence-based identity reads it, re-checks it against its
/// own bounded candidates, vetoes and the current source, and lets the entity type's policy decide whether it may
/// confirm or only propose. Every other path ignores it.
/// </summary>
public sealed record ExtractedEntityReference
{
    /// <summary>The stored entity's ID, mapped from a label the writer was shown; never a model-invented ID.</summary>
    public required string EntityId { get; init; }

    /// <summary>The exact, contiguous words of the current message the reference rests on.</summary>
    public required string Quote { get; init; }

    /// <summary>
    /// True when the writer did not state the reference itself: a fact it wrote names the stored entity by its exact
    /// stored name. Evidence-based identity keeps an implied reference only when its checks confirm it; otherwise the
    /// mention is dropped, with no proposal and no adjudication, and the fact stays as it was.
    /// </summary>
    public bool Implied { get; init; }

    /// <summary>
    /// ER-REFUSE-TO-ASK: true when the store-aware writer gave the reference but its writer contract turned it away, because
    /// the mention's text does not use the stored entity's name. Evidence-based identity only offers that stored entity to
    /// the identity adjudicator as a candidate held for review, and never confirms on the reference itself: only the
    /// adjudicator's quoted "same", where the type policy allows it, can. Ignored, as if there were no reference, unless
    /// <c>IdentityResolutionOptions.OfferRefusedWriterReferences</c> is on.
    /// </summary>
    public bool Offered { get; init; }

    /// <summary>
    /// ER-FULL-NAME: true, with <see cref="Implied"/>, when the writer's reply did not mention the stored person but the
    /// current message says their exact name of two or more name words
    /// (<c>LlmExtractionOptions.MemoryWriterFullNameMentions</c>). Identity re-checks it as any implied reference; the flag
    /// only names its origin on the decision (<c>writer_reference_full_name</c>).
    /// </summary>
    public bool FullName { get; init; }

    /// <summary>
    /// LINK-SLICE: true, with <see cref="Implied"/>, for a candidate link the writer's rules propose where today's guards
    /// refuse one (<c>LlmExtractionOptions.MemoryWriterGatedCandidates</c>): a fact end, or a stored name the message says
    /// while the reply is silent about it, that names exactly one shown stored person, organisation or place. Evidence-based
    /// identity confirms it only when a reader, shown what the store has bound to that entity, says the message means it;
    /// otherwise it is dropped as any refused implied reference is (decision code <c>gated_link</c>).
    /// </summary>
    public bool Gated { get; init; }

    /// <summary>
    /// LINK-FACT-ENDS: true, with <see cref="Implied"/> and <see cref="Gated"/>, for a fact end the message says whole that
    /// names exactly one live stored person, organisation or place of the owner the writer was not shown
    /// (<c>IdentityResolutionOptions.DecideStoredFactEnds</c>). It is decided as any gated candidate is, after one more
    /// check: a name whose words are all inside another candidate's longer name is refused before the reader is asked.
    /// The flag names its origin on the decision (<c>identity_fact_end</c>).
    /// </summary>
    public bool FactEnd { get; init; }
}
