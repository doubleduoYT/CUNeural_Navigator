using BepInEx.Bootstrap;
using UnityEngine;
using CUNeural.Navigator.Core;
using CUNeural.Runtime.Input;
using CUNeural.Runtime.Observation;

namespace CUNeural.Navigator
{
    public partial class NavigatorPlugin
    {
        NavigationClient client;
        int resolvedFrame = -1;
        Keys resolved;
        ArbitrationRuntime runtime => ArbitrationRuntime.Shared;

        void Attach()
        {
            if (!Chainloader.PluginInfos.ContainsKey(AssistId)) return;
            client = new NavigationClient(() => {
                if (!isActiveAndEnabled) return Keys.None;
                BeforeGameInput();
                return Virtual;
            }, () => {
                if (targeting || (agent != null && agent.Active)) CancelNavigation("shared safety or override");
            });
            runtime.Register(client);
            runtime.FrameResolved += Resolved;
            Logger.LogInfo("runtime=v1 host=Assist");
        }

        void Resolved(RuntimeFrame frame, GameSnapshot snapshot)
        {
            resolved = client.Resolve(frame);
            resolvedFrame = Time.frameCount;
            if (frame.Inhibited && targeting) CancelNavigation("shared inhibit");
        }

        void Detach()
        {
            if (client == null) return;
            runtime.FrameResolved -= Resolved;
            runtime.Unregister(client);
            client = null;
        }
    }
}
