using DeviceControl.App.Windows.Startup;
using Xunit;

namespace DeviceControl.Integration.Windows.Tray;

public sealed class ShutdownSequenceTests
{
    [Fact]
    public void RunExecutesEveryStepOnce()
    {
        var sequence = new ShutdownSequence();
        var calls = 0;

        sequence.Add(() => calls++);
        sequence.Add(() => calls++);

        Assert.True(sequence.Run());
        Assert.True(sequence.IsCompleted);

        Assert.False(sequence.Run());
        Assert.Equal(2, calls);
    }

    [Fact]
    public void AFailingStepDoesNotSkipTheRest()
    {
        var sequence = new ShutdownSequence();
        var calls = 0;

        sequence.Add(() => calls++);
        sequence.Add(() => throw new InvalidOperationException("step failed"));
        sequence.Add(() => calls++);

        Assert.True(sequence.Run());
        Assert.Equal(2, calls);
    }

    [Fact]
    public void StepsAddedAfterRunAreIgnored()
    {
        var sequence = new ShutdownSequence();
        var calls = 0;

        Assert.True(sequence.Run());
        sequence.Add(() => calls++);

        Assert.False(sequence.Run());
        Assert.Equal(0, calls);
    }
}
