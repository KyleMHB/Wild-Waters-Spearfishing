using Verse;

namespace Spearfishing;

// Binds Endless Horizon's API and registers every edge layer, the build step and the callbacks, once. A static constructor on
// startup, not the mod's constructor: it runs after every mod's constructor, so Endless Horizon has set up its own Waves scope
// whatever the load order, and before any map is drawn, while Endless Horizon still takes registrations. Without Endless
// Horizon nothing is looked up, registered or logged.
[StaticConstructorOnStartup]
internal static class HorizonStartup
{
    static HorizonStartup()
    {
        if (!HorizonBridge.Initialize()) return;
        HorizonEdge.RegisterCallbacks();
        ReefBeyondEdge.RegisterEdgeLayers();
        SoftSurfStep.RegisterEdgeLayers();
    }
}
