namespace Rat.Core;

/// <summary>
/// Keeps a loading screen alive through a long synchronous load (a map's import and lighting). Loading code calls
/// <see cref="Pulse"/> between steps, and wraps a single long CPU-only step (parsing a big file) in
/// <see cref="Run{T}"/>; while a loading screen has installed a <see cref="Handler"/>, those redraw it and keep the
/// window responding. With none installed, both cost nothing. Main thread only.
/// </summary>
public static class LoadingPump
{
    /// <summary>Redraws the loading screen if a frame is due (set by the loading screen while it's up).</summary>
    public static Action Handler;

    public static bool Active => Handler != null;

    public static void Pulse() => Handler?.Invoke();

    /// <summary>Runs <paramref name="work"/>: here, or (with a loading screen up) on a worker thread while this one
    /// keeps the screen going. Only for work that touches no GPU, window or main-thread-only state.</summary>
    public static T Run<T>(Func<T> work)
    {
        if (Handler is not { } pump) return work();
        var task = Task.Run(work);
        var done = ((IAsyncResult)task).AsyncWaitHandle;
        while (!done.WaitOne(5)) pump();
        return task.GetAwaiter().GetResult();   // a failure throws as it would have here, not wrapped
    }
}
