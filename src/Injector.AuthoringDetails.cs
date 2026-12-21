using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Ugevr;
using UnityEngine;

public partial class Injector
{

    // The cooperative host owns the laser hit and trigger and passes the exact
    // pointed object with its approved inventory scope. Opening Details does
    // not authorize any component invocation or action binding.
    public AuthoringStatus OpenControlledAuthoringDetails(ReadControlledPanelPointer reader,
        AuthoringBrowser browser, GameObject[] approvedRoots, GameObject pointed,
        out AuthoringSelectionDetails details)
    {
        details = null;
        if (Thread.CurrentThread != panelThread) return AuthoringStatus.WrongThread;
        if (reader == null || reader.GetInvocationList().Length != 1 || browser == null)
            return AuthoringStatus.InvalidScope;
        if (panelReader != null || readingPanel || !PanelEligible() || !RecenterPanelStereo.Supported)
            return AuthoringStatus.Unavailable;
        AuthoringSelectionDetails snapshot;
        var status = browser.SnapshotPointedObject(approvedRoots, pointed, out snapshot);
        if (status != AuthoringStatus.Unique) return status;
        if (!OpenControlledPanel(reader, ControlledPanelPlacement.Fixed)) return AuthoringStatus.Unavailable;
        var lines = new List<string>();
        lines.Add("SNAPSHOT REV " + snapshot.SnapshotRevision.ToString(CultureInfo.InvariantCulture));
        lines.Add("READ ONLY  NO ACTION BINDING");
        lines.Add("BINDING BY SCENE AND PATH");
        lines.Add("SCENE " + snapshot.Selector.SceneName);
        string[] path = snapshot.Selector.Path;
        for (int i = 0; i < path.Length; i++)
            lines.Add("PATH " + (i + 1).ToString(CultureInfo.InvariantCulture) + "  " + path[i]);
        string[] components = snapshot.ComponentTypes;
        lines.Add("COMPONENTS " + components.Length.ToString(CultureInfo.InvariantCulture));
        for (int i = 0; i < Math.Min(components.Length, 12); i++)
        {
            var component = components[i];
            int qualifier = component.IndexOf(',');
            lines.Add(qualifier < 0 ? component : component.Substring(0, qualifier));
        }
        if (components.Length > 12) lines.Add("MORE COMPONENTS IN SNAPSHOT");
        panelAuthoringLines = lines.ToArray();
        details = snapshot;
        return AuthoringStatus.Unique;
    }
}
