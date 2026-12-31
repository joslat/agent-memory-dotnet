using AgentMemory.Abstractions.Domain;

namespace AgentMemory.Abstractions.Services;

/// <summary>
/// TRACE-2a: receives one <see cref="Domain.IdentityTraceRecord"/> per write-time identity decision. Opt-in: with no sink registered
/// the library does no trace work, allocates nothing for it beyond a null check, and changes no query, prompt or stored datum.
/// A sink must be thread-safe, must not throw (the library swallows what it does throw), and must not block.
/// </summary>
public interface IIdentityTraceSink
{
    /// <summary>Takes one record. Called synchronously on the deciding path, so it must return quickly.</summary>
    void Record(IdentityTraceRecord record);
}
