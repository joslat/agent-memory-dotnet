using System.Diagnostics.CodeAnalysis;

namespace AgentMemory.Gate;

/// <summary>How a recall fills the prompt once the gate is added.</summary>

public enum MemoryGateMode
{
    /// <summary>
    /// Recall as without the gate: every memory type searched, cut by the similarity floor
    /// (<c>RecallOptions.MinSimilarityScore</c>, 0.7) and a cap per type. Also what <see cref="Judge"/> falls back to when
    /// no judge answers in time.
    /// </summary>
    Floor = 0,

    /// <summary>
    /// Every memory type searched wide; the judges score every memory found; what reaches
    /// <see cref="MemoryGateOptions.Threshold"/> goes in. The mode the measurements selected.
    /// </summary>
    Judge = 1,

    /// <summary>
    /// Every memory found, no cut and no judge: the fan-out delivered whole. For a host that values accuracy over tokens:
    /// measured, it carried ten to seventeen times the memory tokens of <see cref="Judge"/>, and replies from it were
    /// graded about five points more accurate.
    /// </summary>
    Everything = 2,
}

/// <summary>One decision-model endpoint speaking the System One protocol (TypeSafe's JEV online, or a local server).</summary>

public sealed class SystemOneEndpoint
{
    /// <summary>A name for diagnostics ("jev", "laya").</summary>
    public string Name { get; set; } = "jev";

    /// <summary>The endpoint, e.g. <c>https://api.typesafe.ai/v1/systemone</c> or <c>http://127.0.0.1:8765/v1/systemone</c>.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>
    /// The environment variable holding the key (never logged); null for an unauthenticated local server.
    /// When configured but missing or blank, this judge fails without an HTTP request and follows the
    /// normal fallback/cooldown policy. Supplying a key permits a later attempt, after any active cooldown.
    /// </summary>
    public string? KeyVariable { get; set; }

    /// <summary>The model the endpoint is asked for.</summary>
    public string Model { get; set; } = "jev-latest";

    /// <summary>
    /// This judge's share of the blended score. Measured: JEV 0.8 and Laya 0.2. Weights are normalised over the judges
    /// that answered, so one judge down leaves the other's score, not a smaller one.
    /// </summary>
    public double Weight { get; set; } = 1.0;

    /// <summary>
    /// The bar a memory must reach when this judge alone answered its memory type (the other judges failed or were late),
    /// for a judge measured alone at a bar of its own. Null: <see cref="MemoryGateOptions.Threshold"/>. Measured: Laya
    /// alone at 0.01 (JEV alone, and the pair, at 0.23).
    /// </summary>
    public double? Threshold { get; set; }
}

/// <summary>
/// The gate's settings (<see cref="GateServiceCollectionExtensions.AddAgentMemoryGate(Microsoft.Extensions.DependencyInjection.IServiceCollection, Action{MemoryGateOptions})"/>,
/// or from the configuration section <see cref="GateServiceCollectionExtensions.SectionName"/>).
/// </summary>
public sealed class MemoryGateOptions
{
    /// <summary>How recall fills the prompt. <see cref="MemoryGateMode.Judge"/> once the gate is added.</summary>
    public MemoryGateMode Mode { get; set; } = MemoryGateMode.Judge;

    /// <summary>The judges, blended by <see cref="SystemOneEndpoint.Weight"/>.</summary>
    public IList<SystemOneEndpoint> Judges { get; set; } = [];

    /// <summary>
    /// A memory goes in when its blended probability reaches this. 0.23 was chosen by cross-validation for JEV, alone or
    /// with Laya, at a clutter budget of 6% of the unneeded memories found.
    /// </summary>
    public double Threshold { get; set; } = 0.23;

    /// <summary>How many memories each type is asked for in the wide search (with no similarity floor).</summary>
    public int WideLimit { get; set; } = 50;

    /// <summary>
    /// In Judge mode, ask one relevance question for a verified current person
    /// relationship and the activities it supports. Requires owner-only
    /// PersonActionOnly recall with ranked verification and no projection.
    /// With strict source verification an accepted group needs a final
    /// store check after the vote. Each fact still consumes its own slot.
    /// When a verified group is offered, the gate and any compound planner
    /// use a nonblank RecallRequest.Question for the current turn of the
    /// entire batch. The joined retrieval query is unchanged.
    /// Off by default with no extra
    /// evidence collection, queries, calls or changes to judge input or output.
    /// </summary>
    public bool JudgeVerifiedPersonAnswers { get; set; }

    /// <summary>
    /// In joint Judge mode with live source verification, elide an explicitly
    /// rejected activity from exact single-statement copies in recalled chat.
    /// An exact relative clause can be omitted while preserving the actor
    /// and the complete relationship that follows it.
    /// With previous-role confirmation, the verified boundary can also
    /// preserve an explicit “same” reference and the returning name.
    /// When additive recall is enabled this can excerpt both statements of
    /// an explicitly rejected same-verb pair, only with both citations.
    /// Leaves stored messages and the judge's input unchanged. Off by default
    /// with no excerpt checks, queries, calls or changes to the prompt.
    /// </summary>
    public bool OmitRejectedPersonActivity { get; set; }

    /// <summary>
    /// The judges' deadline. The judges are asked at once; at the deadline the gate keeps whoever answered: each memory type
    /// is judged by the judges that answered it in time (both blended, or one alone at its own
    /// <see cref="SystemOneEndpoint.Threshold"/>), a memory type no judge answered in time takes the similarity floor's
    /// memories of that type, and when no judge answered at all recall is <see cref="MemoryGateMode.Floor"/>. A late judge
    /// is not counted as a failure. A gate other than the System One gate is cancelled at the deadline and recall takes the
    /// floor. Compound planning and part judging share the remaining time and preserve the completed baseline on timeout.
    /// </summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Experimental compound-question judging over the existing candidate pool. Off by default:
    /// no planner resolution, detector/splitter calls, extra gate calls or prompt/metadata changes.
    /// On: the original gate decision is preserved, with at most three additional focuses within
    /// the remaining <see cref="Timeout"/>. Each vote uses its own threshold.
    /// No quality benefit is established. Presets do not enable it.
    /// </summary>
    [Experimental("AMGATE001")]
    public bool CompoundQuestions { get; set; }

    /// <summary>
    /// Explicit System One endpoint used by the built-in compound planner to detect multiple needs.
    /// Also requires the host's IChatClient for splitting. Missing either preserves baseline retrieval.
    /// Unused when <see cref="CompoundQuestions"/> is false or a custom planner is registered.
    /// </summary>
    [Experimental("AMGATE001")]
    public SystemOneEndpoint? CompoundDetector { get; set; }

    /// <summary>
    /// A file of labelled turns (JSON: <c>[{ "turn", "types": [...], "memories": [...] }]</c>); the judge is shown the
    /// three most similar as examples of what a reply needed. Optional; without it the judge sees no examples.
    /// </summary>
    public string? ExamplesPath { get; set; }

    /// <summary>How many examples the judge is shown when <see cref="ExamplesPath"/> is set.</summary>
    public int Examples { get; set; } = 3;

    /// <summary>
    /// Whether the write path asks the selected judge (<see cref="UpdateJudgeName"/>) whether each new fact or preference replaces a stored one
    /// (<c>ExtractionOptions.UpdateJudgeThreshold</c>, 0.65), and, with the store-aware writer, whether each
    /// closing it names is one (<c>ExtractionOptions.NamedClosingThreshold</c>, 0.60). Off: the write path without a judge,
    /// and the writer's closings are not applied unless the host's chat model judges them
    /// (<c>LlmExtractionOptions.ChatModelUpdateJudge</c>, which also steps in when this judge fails).
    /// </summary>
    public bool UpdateJudge { get; set; }

    /// <summary>
    /// Exact name in <see cref="Judges"/> permitted to judge storage closings. Null preserves the legacy
    /// first-configured endpoint. Does not affect retrieval weights or override <see cref="UpdateJudge"/>.
    /// A selected judge's failure goes to the host closing fallback, never another retrieval judge.
    /// </summary>
    public string? UpdateJudgeName { get; set; }

    /// <summary>
    /// A judge that failed this many calls in a row (an error, no connection, or the HTTP client's own timeout) is left out
    /// for <see cref="JudgeCooldown"/>, then asked once: an answer brings it back, another failure leaves it out for another
    /// cool-down. Meanwhile recall goes on without it (the floor when no judge is left) and the update judge closes nothing;
    /// the log, the span and the gate's trace say so. 3 by default; 0 asks every judge on every call, as before. Not counted:
    /// a recall cut by <see cref="Timeout"/>, which already caps what a slow judge costs.
    /// </summary>
    public int JudgeFailuresBeforeCooldown { get; set; } = 3;

    /// <summary>How long a judge that kept failing is left out before it is asked again (<see cref="JudgeFailuresBeforeCooldown"/>).</summary>
    public TimeSpan JudgeCooldown { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The gate's half of the Recommended preset (<c>MemoryOptions.CreateRecommended()</c>): the judge fills the prompt
    /// (<see cref="MemoryGateMode.Judge"/>) and the write path asks it about replacements and the writer's closings
    /// (<see cref="UpdateJudge"/>). The judges themselves are the host's to add (<see cref="Judges"/>, or the configuration
    /// section): with none, recall falls back to <see cref="MemoryGateMode.Floor"/>, and the writer's closings are confirmed
    /// by the host's chat model when the extraction half of the preset is on (<c>LlmExtractionOptions.ApplyRecommended()</c>).
    /// Returns this instance.
    /// </summary>
    public MemoryGateOptions ApplyRecommended()
    {
        Mode = MemoryGateMode.Judge;
        UpdateJudge = true;
        return this;
    }
}
