using Rat.Core;
using Xunit;

namespace Rat.Engine.Tests;

/// <summary>The loading pump: free with no loading screen, and with one it keeps pulsing through a long step that
/// runs on a worker.</summary>
[Collection("Engine")]
public class LoadingPumpTests
{
    [Fact]
    public void WithNoScreenItRunsInlineAndPulsesAreFree()
    {
        Assert.Null(LoadingPump.Handler);
        int thread = Environment.CurrentManagedThreadId;
        Assert.Equal(thread, LoadingPump.Run(() => Environment.CurrentManagedThreadId));
        LoadingPump.Pulse();
    }

    [Fact]
    public void WithAScreenUpALongStepKeepsItPumping()
    {
        int pulses = 0;
        LoadingPump.Handler = () => pulses++;
        try
        {
            int thread = Environment.CurrentManagedThreadId;
            int worker = LoadingPump.Run(() =>
            {
                Thread.Sleep(100);
                return Environment.CurrentManagedThreadId;
            });
            Assert.NotEqual(thread, worker);
            Assert.True(pulses >= 5, $"{pulses} pulses");
            Assert.Throws<InvalidOperationException>(() => LoadingPump.Run<int>(() => throw new InvalidOperationException("bad file")));
        }
        finally
        {
            LoadingPump.Handler = null;
        }
    }
}
