#if DEBUG
namespace EncDotNet.SoundCharts.AgentProbe;

/// <summary>
/// A request the agent probe can't carry out, such as an unknown action or
/// a missing argument: answered with HTTP 400 and the message, without a
/// stack trace.
/// </summary>
internal sealed class AgentProbeException : Exception
{
    /// <summary>Initializes a new instance.</summary>
    /// <param name="message">What was wrong with the request.</param>
    public AgentProbeException(string message)
        : base(message)
    {
    }
}
#endif
