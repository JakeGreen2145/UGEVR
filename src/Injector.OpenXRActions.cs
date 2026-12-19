using System;
using Ugevr;

namespace Ugevr
{
    internal sealed partial class OpenXRD3D11Scheduler
    {
        internal IntPtr ActionToken { get { return host.ActionToken; } }
    }

    internal sealed partial class OpenXRBuiltInOwner
    {
        internal OpenXRActionRoute ActionRoute { get; private set; }
        internal void EnablePairedActions() { ActionRoute = new OpenXRActionRoute(scheduler.ActionToken); }
        partial void CheckActionCleanup(OpenXRD3D11Host.Status final)
        {
            if (ActionRoute != null && final.FailedCall != IntPtr.Zero &&
                System.Runtime.InteropServices.Marshal.PtrToStringAnsi(final.FailedCall) == "action cleanup")
                throw new InvalidOperationException("OpenXR action cleanup unconfirmed. Restart the player. " + final);
        }
        partial void CaptureActions(OpenXRD3D11Handoff.Frame frame)
        {
            if (ActionRoute != null) ActionRoute.Capture(frame);
        }
    }
}

public partial class Injector
{
    bool pairedActions;
    partial void SelectPairedActions(string loader)
    {
        const string flag = "-ugevrPairedActions";
        foreach (var arg in Environment.GetCommandLineArgs()) {
            if (!arg.StartsWith(flag, StringComparison.OrdinalIgnoreCase)) continue;
            if (pairedActions || arg != flag || loader == null)
                throw new InvalidOperationException("Expected one scripted paired action flag with the explicit OpenXR loader");
            pairedActions = true;
        }
        if (!pairedActions) return;
        if (Config.Bind("Input","GameplayInputProfile","none","Gameplay route").Value != "none" ||
            Config.Bind("Input","AllowOpenVrGamepadDiagnostic",false,"Gamepad diagnostic").Value ||
            Config.Bind("Input","AllowRewiredInputDiagnostic",false,"Rewired diagnostic").Value ||
            Config.Bind("Diagnostics","AllowEngineInputExperiment",false,"Input experiment").Value)
            throw new InvalidOperationException("Scripted actions require exclusive input");
    }
    partial void StartPairedActions()
    {
        if (pairedActions && !stopXR) openXR.EnablePairedActions();
    }
    partial void DeliverPairedActions(OpenXRD3D11Scheduler.Pass pass)
    {
        if (!pairedActions) return;
        if (pass == OpenXRD3D11Scheduler.Pass.Submitted) openXR.ActionRoute.Commit(openXR.LastScheduled);
        else if (pass != OpenXRD3D11Scheduler.Pass.Pending) openXR.ActionRoute.Revoke();
    }
    partial void ClosePairedActions(bool replacing)
    {
        if (!pairedActions || openXR == null || openXR.ActionRoute == null) return;
        try { openXR.ActionRoute.Close(); }
        catch (Exception failure)
        {
            if (replacing) throw;
            Logger.LogError("OpenXR action cleanup failed. " + failure);
        }
    }
}
