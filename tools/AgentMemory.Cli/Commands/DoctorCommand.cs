using AgentMemory.Abstractions.Services;

namespace AgentMemory.Cli.Commands;

/// <summary>
/// <c>doctor [--owner &lt;id&gt;] [--samples &lt;n&gt;]</c> (TOOL-doctor): the database round trip, what each leg of memory runs at,
/// configuration traps and store health, each finding with its fix. Read-only. The traps are this command's own
/// configuration; a host checks its own by running <see cref="IMemoryDoctor"/> itself. Exit code 1 when a finding is an error.
/// </summary>
public sealed class DoctorCommand(IMemoryDoctor doctor, TextWriter output)
{
    public async Task<int> ExecuteAsync(string? owner, string? samples)
    {
        var count = 20;
        if (samples is not null && (!int.TryParse(samples, out count) || count is < 1 or > 200))
        {
            output.WriteLine("doctor: --samples must be a number from 1 to 200");
            return 2;
        }
        var report = await doctor.CheckAsync(new() { OwnerId = owner, RoundTripSamples = count }).ConfigureAwait(false);
        output.WriteLine($"doctor: {(report.OwnerId is null ? "whole store" : $"owner {report.OwnerId}")} " +
                         "(traps are read from this command's configuration; a host runs IMemoryDoctor to check its own)");
        foreach (var finding in report.Findings)
        {
            var mark = finding.Severity switch
            {
                MemoryDoctorSeverity.Error => "FAIL",
                MemoryDoctorSeverity.Warning => "warn",
                _ => "info"
            };
            output.WriteLine($"  {mark} {finding.Id}: {finding.Message}");
            if (finding.Fix is { } fix) output.WriteLine($"       fix: {fix}");
        }
        output.WriteLine(report.Healthy ? "doctor: no errors" : "doctor: ERRORS found");
        return report.Healthy ? 0 : 1;
    }
}
