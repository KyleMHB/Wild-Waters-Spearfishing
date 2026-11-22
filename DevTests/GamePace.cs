using System;
using RimWorldDevTests;

namespace Spearfishing.DevTests;

// Ticket 36: the cases' real-time windows. Most waits tick as fast as the runner can and draw few frames; a window here ticks
// at a steady rate so frames draw between its ticks. A recorded run (--record) keeps game pace (1x), so clips show the game
// as played; otherwise a window that only needs frames drawn runs at 3x, the same game time in a third of the real time.
// Checks that measure real time (frame timing, the sound clock, eases timed in real seconds) use Wait.Seconds at 1x instead.
internal static class GamePace
{
    public const double FrameCheckSpeed = 3;

    public static bool Recording => RunRecording.Enabled;
    public static double Speed => Recording ? 1 : FrameCheckSpeed;

    // A window of the given game seconds with frames drawn between its ticks.
    public static Wait Watch(double gameSeconds, Action everyTick)
    {
        var wait = Wait.Seconds(gameSeconds / Speed, true, Speed);
        wait.EveryTick = everyTick;
        return wait;
    }
}
