using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor.PackageManager;

internal static class SrpPackages
{
    internal static void Require(string pipeline, string phase)
    {
        if ((pipeline != "URP" && pipeline != "HDRP") || (phase != "pre" && phase != "post"))
            throw new InvalidOperationException("Unexpected SRP package observation phase");
        string[] common = { "com.unity.render-pipelines.core", "com.unity.shadergraph" };
        string[] variant = pipeline == "URP" ? new[] { "com.unity.render-pipelines.universal" } :
            new[] { "com.unity.render-pipelines.high-definition", "com.unity.render-pipelines.high-definition-config",
                    "com.unity.visualeffectgraph" };
        var approved = new HashSet<string>(common);
        approved.UnionWith(variant);
        string pinRoot = Path.GetFullPath("PinnedPackages");
        foreach (string name in approved) {
            var package = PackageInfo.FindForAssetPath("Packages/" + name + "/package.json");
            if (package == null || package.name != name || package.source != PackageSource.Local || package.version != "7.7.1" ||
                !String.Equals(Path.GetFullPath(package.resolvedPath), Path.Combine(pinRoot, package.name),
                               StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected resolved SRP package " + name);
            UnityEngine.Debug.Log("UGEVR_SRP_PACKAGE " + phase + " " + package.name + " " + package.version + " " + package.resolvedPath);
        }
    }
}
