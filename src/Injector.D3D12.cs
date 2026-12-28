#if !UGEVR_V5_MONO
using System;
using System.IO;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    // Only Unity can supply the graphics registry and initialize the plugin.
    // Never pass D3D12 resources to either of the D3D11 frame owners.
    void SelectD3D12()
    {
        if (!openXRRequested)
        {
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
                session = resolved.CreateReporter(process.Id);
            session.Callbacks = callbacks;
        }
        string plugin = Path.Combine(Application.dataPath, "Plugins/x86_64/" + RuntimeDiscovery.D3D12);
        if (IntPtr.Size != 8 || !File.Exists(plugin))
            throw new FileNotFoundException("Unity D3D12 requires the x64 Unity plugin.", plugin);
        var binding = UnityD3D12Scheduler.Read();
        if (binding.Generation == 0)
            throw new InvalidOperationException("Unity D3D12 v7 graphics binding unavailable: " + binding.Result);
        Logger.LogInfo("Selected " + RuntimeDiscovery.D3D12 + " generation=" + binding.Generation);
        // A v7 binding alone proves neither texture states nor consumer retirement.
        // The ordinary Mono camera loop supplies no such owner.
        throw new NotSupportedException(openXRRequested
            ? "D3D12 OpenXR requires a render owner with verified queue access and eye states."
            : "D3D12 OpenVR requires a render owner with verified compositor retirement.");
    }
}
#endif
