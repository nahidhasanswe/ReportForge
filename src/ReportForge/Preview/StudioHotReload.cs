using System.Reflection.Metadata;
using AspNet.Core.ReportForge.Preview;

[assembly: MetadataUpdateHandler(typeof(StudioHotReload))]

namespace AspNet.Core.ReportForge.Preview;

/// <summary>Told by the runtime when hot reload has applied new code, so that the studio can render again.</summary>
internal static class StudioHotReload
{
    public static event Action? Applied;

    // Found and called by name by the hot reload agent.
    internal static void UpdateApplication(Type[]? updatedTypes) => Applied?.Invoke();
}
