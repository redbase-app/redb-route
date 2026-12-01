namespace redb.Route.Core;

/// <summary>
/// A detached step (a <c>WireTap</c>, an asynchronous <c>OnCompletion</c>) found its pool and the pool's queue full
/// under a thread pool profile whose rejected policy is <c>Abort</c>; the branch did not run. Apache Camel's
/// <c>RejectedExecutionException</c>.
/// </summary>
public sealed class RejectedExecutionException : Exception
{
    /// <summary>Creates the exception for a rejected branch.</summary>
    public RejectedExecutionException(string message) : base(message)
    {
    }
}
