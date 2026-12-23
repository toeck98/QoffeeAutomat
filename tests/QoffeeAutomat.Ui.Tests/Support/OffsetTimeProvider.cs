namespace QoffeeAutomat.Ui.Tests.Support;

/// <summary>
/// A clock that runs in real time but shows a time that a test can move forward: the timers (delays, periodic timers) keep
/// their real durations, so a test shortens the intervals of the page, and it moves the clock to get past a deadline.
/// </summary>
internal sealed class OffsetTimeProvider : TimeProvider
{
    private long _offsetTicks;

    public TimeSpan Offset
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));
        set => Interlocked.Exchange(ref _offsetTicks, value.Ticks);
    }

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
}
