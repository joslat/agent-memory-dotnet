namespace AgentMemory.Abstractions.Services;

/// <summary>What one doctor check looks at.</summary>
public sealed record MemoryDoctorRequest
{
    /// <summary>The owner whose store health is read; null reads the whole store.</summary>
    public string? OwnerId { get; init; }

    /// <summary>How many one-statement reads time the database round trip, 1 to 200 (after three to warm up).</summary>
    public int RoundTripSamples { get; init; } = 20;
}

/// <summary>How much a doctor finding matters.</summary>
public enum MemoryDoctorSeverity
{
    /// <summary>What runs, or a count that needs nothing done.</summary>
    Info,
    /// <summary>A setting or a state that costs something (waiting, splits, skipped memories); the finding says the fix.</summary>
    Warning,
    /// <summary>The store breaks a rule every write keeps, or cannot be reached.</summary>
    Error
}

/// <summary>One thing the doctor found, with the fix when there is one.</summary>
public sealed record MemoryDoctorFinding
{
    /// <summary>A stable id, such as <c>database.round-trip</c> or <c>trap.no-idle-check</c>.</summary>
    public required string Id { get; init; }
    /// <summary>How much it matters.</summary>
    public required MemoryDoctorSeverity Severity { get; init; }
    /// <summary>What was found, in a sentence.</summary>
    public required string Message { get; init; }
    /// <summary>How many, when the finding counts something.</summary>
    public long? Count { get; init; }
    /// <summary>What to do about it; null when nothing is needed.</summary>
    public string? Fix { get; init; }
}

/// <summary>Everything one doctor check found.</summary>
public sealed record MemoryDoctorReport
{
    /// <summary>The owner whose store health was read; null for the whole store.</summary>
    public string? OwnerId { get; init; }
    /// <summary>The findings: the database, what runs, configuration traps, then store health.</summary>
    public IReadOnlyList<MemoryDoctorFinding> Findings { get; init; } = Array.Empty<MemoryDoctorFinding>();
    /// <summary>Whether nothing was found at <see cref="MemoryDoctorSeverity.Error"/>.</summary>
    public bool Healthy => Findings.All(finding => finding.Severity != MemoryDoctorSeverity.Error);
}

/// <summary>
/// TOOL-doctor: one read-only check a host runs against its own memory. It times the database round trip, says what
/// each leg of memory runs at, flags configuration traps (identity with nothing that can confirm a repeat, recall waiting
/// for its read note, no idle-connection check) in this host's own options, and reports store health (the integrity
/// rules, open identity proposals, creation times stored as text). It writes nothing. A check that cannot run says why.
/// </summary>
public interface IMemoryDoctor
{
    /// <summary>Run the check.</summary>
    Task<MemoryDoctorReport> CheckAsync(MemoryDoctorRequest request, CancellationToken cancellationToken = default);
}
