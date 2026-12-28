using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Ugevr;
using UnityEngine;

public partial class Injector
{

    public delegate bool RunSessionLua(OpenVrPoseHost host, string operation, string approval, out string detail);

    Thread authoringSessionThread;
    AuthoringBrowser sessionAuthoringBrowser;
    Func<GameObject[]> sessionAuthoringRoots;
    Func<GameObject> sessionPointedObject;
    SessionVisualAttachment sessionAttachment;
    RunSessionLua sessionLua;

    // The trusted Unity host supplies the same scope and pointer used by its authoring UI.
    public bool RegisterSessionAuthoring(Func<GameObject[]> roots, Func<GameObject> pointed,
        SessionVisualAttachment attachment)
    {
        if (!CanRegisterSessionExtension() || sessionAuthoringBrowser!=null ||
            roots==null || pointed==null || roots.GetInvocationList().Length!=1 || pointed.GetInvocationList().Length!=1)
            return false;
        sessionAuthoringBrowser=new AuthoringBrowser(authoringSessionThread, true);
        sessionAuthoringRoots=roots;
        sessionPointedObject=pointed;
        sessionAttachment=attachment;
        return true;
    }

    public bool RegisterSessionLua(RunSessionLua handler)
    {
        if (!CanRegisterSessionExtension() || !enablePoseHost || sessionLua!=null ||
            handler==null || handler.GetInvocationList().Length!=1) return false;
        sessionLua=handler;
        return true;
    }

    bool CanRegisterSessionExtension()
    {
        return Thread.CurrentThread==authoringSessionThread && !quitting && session!=null && session.Available;
    }

    void ApplyAuthoringSessionCommand(SessionCommand command, bool superseded)
    {
        bool success=false;
        string detail="The session extension is unavailable.";
        try
        {
            if (superseded || !CanRegisterSessionExtension() || !session.IsPendingRevision(command.Revision))
                detail="Session extension command superseded or outside the frame owner.";
            else if (active && runtimeReady && !draining && !tracking.Paused && !quitting)
            {
                if (command.Extension.StartsWith("editor-", StringComparison.Ordinal))
                    success=ApplyInWorldEditorCommand(command.Extension, out detail);
                else
                switch (command.Extension)
                {
                    case "inspect":
                        if (sessionAuthoringBrowser==null) break;
                        AuthoringSelectionDetails snapshot;
                        var status=sessionAuthoringBrowser.SnapshotPointedObject(
                            sessionAuthoringRoots(), sessionPointedObject(), out snapshot);
                        success=status==AuthoringStatus.Unique;
                        detail=success ? SelectionSummary(snapshot) : status.ToString();
                        break;
                    case "attachment-save":
                    case "attachment-reload":
                    case "attachment-detach":
                        if (sessionAttachment==null) break;
                        status=sessionAttachment.Execute(command.Extension, sessionAuthoringRoots);
                        success=status==AuthoringStatus.Unique || status==AuthoringStatus.Complete;
                        detail=status.ToString();
                        break;
                    case "lua-load":
                    case "lua-reload":
                    case "lua-status":
                    case "lua-disable":
                        if (sessionLua!=null)
                            success=sessionLua(PoseHost, command.Extension, command.ExtensionApproval, out detail);
                        break;
                }
            }
        }
        catch (Exception error) { detail=error.GetType().Name+": "+error.Message; }
        session.AcknowledgeExtension(command, success, detail);
        Publish(true);
    }

    static string SelectionSummary(AuthoringSelectionDetails snapshot)
    {
        var result=new System.Text.StringBuilder();
        result.Append(snapshot.Selector.SceneName).Append(" / ").Append(string.Join(" / ",snapshot.Selector.Path));
        var components=snapshot.ComponentTypes;
        for (int i=0; i<Math.Min(12,components.Length); ++i)
        {
            int end=components[i].IndexOf(',');
            result.Append(" | ").Append(end<0 ? components[i] : components[i].Substring(0,end));
        }
        if (components.Length>12) result.Append(" | additional components omitted");
        return result.ToString();
    }

    void NotifyEyeResize(ulong previousGeneration)
    {
        var listener=sessionLua==null ? null : sessionLua.Target as IEyeResizeListener;
        if (listener==null || PoseHost==null || !CanRegisterSessionExtension()) return;
        try { listener.OnEyeResize(PoseHost,previousGeneration,generation); }
        catch (Exception error) { Logger.LogWarning("Session Lua eye resize failed: "+error); }
    }

    void SuspendAuthoringSessionCommands()
    {
        StopInWorldEditor();
        try { if (sessionAttachment!=null) sessionAttachment.Detach(); }
        catch (Exception error) { Logger.LogWarning("Session attachment detach failed: "+error.GetType().Name); }
        try
        {
            string detail;
            if (sessionLua!=null && !sessionLua(PoseHost,"lua-disable",null,out detail))
                Logger.LogWarning("Session Lua disable failed.");
        }
        catch (Exception error) { Logger.LogWarning("Session Lua disable failed: "+error.GetType().Name); }
    }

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
