namespace redb.Route.Configuration;

/// <summary>
/// The bounds of the pool a detached step runs on (a <c>WireTap</c>, an asynchronous <c>OnCompletion</c>), Apache
/// Camel's thread pool profile. Every such step gets a pool of its own built from a profile: the context's default
/// profile, or a named one the step picks with <c>executorService</c>.
/// <para>
/// At most <see cref="MaxConcurrency"/> branches of one step run at a time and at most <see cref="MaxQueueSize"/> wait;
/// a branch that finds both full is handled by <see cref="RejectedPolicy"/>. Branches are tasks, not threads: the
/// limit bounds how much work a step has in flight, not how many threads it holds.
/// </para>
/// </summary>
public sealed class ThreadPoolProfile
{
    /// <summary>Branches of one step that run at a time (Camel <c>maxPoolSize</c>). Default: 20.</summary>
    public int MaxConcurrency { get; set; } = 20;

    /// <summary>Branches of one step that wait for a free slot (Camel <c>maxQueueSize</c>). Default: 1000.</summary>
    public int MaxQueueSize { get; set; } = 1000;

    /// <summary>
    /// What a branch that finds the pool and its queue full does (Camel <c>rejectedPolicy</c>). Default:
    /// <see cref="ThreadPoolRejectedPolicy.CallerRuns"/>, so nothing is lost and the source slows down.
    /// </summary>
    public ThreadPoolRejectedPolicy RejectedPolicy { get; set; } = ThreadPoolRejectedPolicy.CallerRuns;

    /// <summary>Checks the bounds; <paramref name="name"/> names the profile in the message.</summary>
    internal void Validate(string name)
    {
        if (MaxConcurrency < 1)
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrency), MaxConcurrency,
                $"Thread pool profile '{name}': MaxConcurrency must be at least 1.");
        if (MaxQueueSize < 0)
            throw new ArgumentOutOfRangeException(nameof(MaxQueueSize), MaxQueueSize,
                $"Thread pool profile '{name}': MaxQueueSize must not be negative.");
        if (!Enum.IsDefined(RejectedPolicy))
            throw new ArgumentOutOfRangeException(nameof(RejectedPolicy), RejectedPolicy,
                $"Thread pool profile '{name}': unknown RejectedPolicy.");
    }

    /// <summary>Whether <paramref name="other"/> sets the same bounds.</summary>
    internal bool SameAs(ThreadPoolProfile other) =>
        MaxConcurrency == other.MaxConcurrency
        && MaxQueueSize == other.MaxQueueSize
        && RejectedPolicy == other.RejectedPolicy;

    /// <summary>A copy, so a profile registered with a context is not changed through the caller's instance.</summary>
    internal ThreadPoolProfile Copy() => new()
    {
        MaxConcurrency = MaxConcurrency,
        MaxQueueSize = MaxQueueSize,
        RejectedPolicy = RejectedPolicy,
    };

    /// <inheritdoc />
    public override string ToString() =>
        $"MaxConcurrency={MaxConcurrency}, MaxQueueSize={MaxQueueSize}, RejectedPolicy={RejectedPolicy}";
}

/// <summary>What a branch that finds its pool and the pool's queue full does (Camel's rejected policies).</summary>
public enum ThreadPoolRejectedPolicy
{
    /// <summary>The caller runs the branch itself before it goes on: nothing is lost, the source slows down.</summary>
    CallerRuns,

    /// <summary>The branch is dropped, counted and logged; the caller goes on at once.</summary>
    Discard,

    /// <summary>The caller's step fails with <see cref="Core.RejectedExecutionException"/>, which its route can handle.</summary>
    Abort,
}
