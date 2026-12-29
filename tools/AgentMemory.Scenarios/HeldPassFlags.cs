using System.Globalization;
using AgentMemory.Abstractions.Options;

namespace AgentMemory.Scenarios;

/// <summary>
/// HELD-RECORD-PASS (design 41) switches of the scenario tool: <c>--identity-held-pass</c> turns the pass on at the end of each
/// session of the writing loop; <c>--held-pass-model</c> gives its reader another model than the writer's;
/// <c>--held-pass-effort</c> names the reasoning effort ("omit" sends none); <c>--held-pass-min-candidates</c> is
/// <see cref="HeldRecordPassOptions.MinCandidates"/> (2: shared names only);.
/// With none of them nothing changes. An option without <c>--identity-held-pass</c> is refused, so a run is never silently the base.
/// </summary>
internal sealed record HeldPassSettings(bool Enabled, string? Model, string? Effort, int MinCandidates)
{
    /// <summary>The settings of a run that did not name the pass.</summary>
    public static HeldPassSettings Off { get; } = new(false, null, null, 1);

    /// <summary>Sets the identity options' pass from these settings; with the pass off, the options are left exactly as they were.</summary>
    public void Apply(IdentityResolutionOptions options)
    {
        if (!Enabled) return;
        options.HeldRecordPass = new HeldRecordPassOptions
        {
            Enabled = true, MinCandidates = MinCandidates, ReaderModelId = Model,
            ReasoningEffort = Effort is null or "omit" ? null : Effort,
        };
    }

    /// <summary>The line the run prints for the pass; empty when it is off.</summary>
    public string Describe() => !Enabled ? "" :
        $"HELD-RECORD-PASS: at the end of each session its held records are decided and a sure pick linked (--identity-held-pass); " +
        $"model {(Model ?? "the writer's")}, effort {(Effort ?? "omitted")}, min candidates {MinCandidates.ToString(CultureInfo.InvariantCulture)}.";
}

internal static class HeldPassFlags
{
    private static readonly string[] Efforts = ["omit", "none", "low", "medium", "high", "extra-high"];

    /// <summary>Reads the switches; a bad or missing value, or an option without the pass, throws <see cref="ArgumentException"/>.</summary>
    public static HeldPassSettings Parse(string[] args)
    {
        var enabled = args.Contains("--identity-held-pass");
        var model = Value(args, "--held-pass-model");
        var effort = Value(args, "--held-pass-effort");
        var minimum = Value(args, "--held-pass-min-candidates");
        if (!enabled)
        {
            if (model is not null || effort is not null || minimum is not null || args.Contains("--held-pass-model") ||
                args.Contains("--held-pass-effort") || args.Contains("--held-pass-min-candidates"))
                throw new ArgumentException("--held-pass-* options need --identity-held-pass.");
            return HeldPassSettings.Off;
        }
        if (effort is not null && !Efforts.Contains(effort.ToLowerInvariant()))
            throw new ArgumentException($"--held-pass-effort takes {string.Join(", ", Efforts)}, not '{effort}'.");
        var count = 1;
        if (minimum is not null && (!int.TryParse(minimum, NumberStyles.None, CultureInfo.InvariantCulture, out count) || count is < 1 or > 5))
            throw new ArgumentException($"--held-pass-min-candidates takes a whole number from 1 to 5, not '{minimum}'.");
        return new HeldPassSettings(true, model, effort?.ToLowerInvariant(), count);
    }

    private static string? Value(string[] args, string flag)
    {
        var at = Array.IndexOf(args, flag);
        if (at < 0) return null;
        if (at + 1 >= args.Length || args[at + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"{flag} needs a value.");
        return args[at + 1];
    }
}
