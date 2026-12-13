using UnityEngine;
using VamMcpToolkit;

namespace VPB
{
    public class VpbMcpStorable : JSONStorable { }

    internal static class VpbMcpHost
    {
        internal const string HostId = "vamMcp";
        internal const string KeybindingNamespace = "VPB";

        private static VamMcpTools s_Tools;

        internal static bool Published { get { return s_Tools != null; } }

        internal static void Start(GameObject owner)
        {
            if (s_Tools != null || owner == null) return;
            var host = owner.AddComponent<VpbMcpStorable>();
            host.overrideId = HostId;
            var tools = new VamMcpTools(host, KeybindingNamespace);
            DeclareAll(tools.Tool);
            tools.Register();
            s_Tools = tools;
        }

        /// <summary>Every tool VPB publishes (the published-text tests declare through this too).</summary>
        internal static void DeclareAll(System.Func<string, VamMcpTools.ToolBuilder> tool)
        {
            VpbMcpTagTools.Declare(tool);
            VpbMcpPackages.Declare(tool);
            VpbMcpPerformance.DeclareMeasure(tool);
            VpbMcpPerformance.DeclareTune(tool);
            VpbMcpCache.Declare(tool);
            VpbMcpSettings.Declare(tool);
            VpbMcpOutfit.Declare(tool);
            VpbMcpSceneImport.Declare(tool);
        }

        /// <summary>Advances a running Job tool by one step; VPB's Update() calls it every frame.</summary>
        internal static void Tick()
        {
            if (s_Tools == null) return;
            s_Tools.Tick();
        }

        internal static void Shutdown()
        {
            if (s_Tools == null) return;
            var tools = s_Tools;
            s_Tools = null;
            tools.Dispose();
        }
    }
}
