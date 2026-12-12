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
            VpbMcpTagTools.Declare(tools);
            VpbMcpPackages.Declare(tools);
            VpbMcpPerformance.DeclareMeasure(tools.Tool);
            VpbMcpPerformance.DeclareTune(tools.Tool);
            tools.Register();
            s_Tools = tools;
        }

        /// <summary>Advances a running Job tool by one step; VPB's Update() calls it every frame.</summary>
        internal static void Tick()
        {
            if (s_Tools == null) return;
            NoteFrame();
            s_Tools.Tick();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void NoteFrame()
        {
            try { VpbMcpPerformance.NoteFrame(Time.unscaledDeltaTime); } catch { }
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
