using System;
using System.Threading;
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
        internal void EnablePairedActions(bool local, OpenXRActionSelection selection)
        {
            ActionRoute = new OpenXRActionRoute(scheduler.ActionToken, local, selection);
        }
        partial void CheckActionCleanup(OpenXRD3D11Host.Status final)
        {
            if (final.FailedCall != IntPtr.Zero &&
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
    bool pairedActions, localActions;
    OpenXRActionSelection actionSelection;
    volatile bool bindingRevoked;
    Action unsubscribeBinding;
    Thread localInputThread;
    int localMenus;
    internal ulong LocalMenuGeneration { get; private set; }
    internal int? LocalMenuReleasedFrame { get; private set; }
    partial void SelectPairedActions(string[] args)
    {
        if (resolved.Route.Name == SessionRoute.OpenXr) BindMotionSettings();
        pairedActions = resolved.Route.PairedActions;
        actionSelection = OpenXRActionSelection.Parse(args, pairedActions, () => {
            var entry = Config.Bind("Input", "OpenXRBindingGameId", "",
                "Independent game ID for explicit paired action bindings. Changing it requires a player restart.");
            EventHandler changed = (sender, e) => bindingRevoked = true;
            entry.SettingChanged += changed;
            unsubscribeBinding = () => entry.SettingChanged -= changed;
            return entry.Value;
        });
        if (resolved.Route.Name != SessionRoute.OpenXr) return;
        if (pairedActions && motion.Controls)
            throw new InvalidOperationException("Scripted actions and live Motion controls require separate sessions.");
        if (!pairedActions && !motion.Controls) return;
        localActions = pairedActions && Config.Bind("Input","EnableOpenXRLocalPlayer",false,
            "Deliver scripted paired actions only to an explicitly bound local component.").Value;
        if (Config.Bind("Input","GameplayInputProfile","none","Gameplay route").Value != "none" ||
            Config.Bind("Input","AllowOpenVrGamepadDiagnostic",false,"Gamepad diagnostic").Value ||
            Config.Bind("Input","AllowRewiredInputDiagnostic",false,"Rewired diagnostic").Value ||
            Config.Bind("Diagnostics","AllowEngineInputExperiment",false,"Input experiment").Value)
            throw new InvalidOperationException("Scripted actions require exclusive input");
    }
    partial void StartPairedActions()
    {
        if (!pairedActions || stopXR) return;
        RequireCurrentBindings();
        openXR.EnablePairedActions(localActions, actionSelection);
        if (localActions) localInputThread = Thread.CurrentThread;
    }

    // Scope the hold to the injector, not the current session or recipient.
    // A menu may outlive either, including during session replacement.
    public IDisposable CaptureLocalInputForMenu()
    {
        if (Thread.CurrentThread != localInputThread || !localActions || !OwnsOpenXR() ||
            openXR == null || openXR.ActionRoute == null)
            throw new InvalidOperationException("Expected the active local injector on its Unity thread");
        var hold = new LocalMenu(this);
        checked { ++LocalMenuGeneration; ++localMenus; }
        try {
            // Seal new bindings before cancelling the old one. Leave any captured
            // stereo frame intact so that its eventual commit can drain normally.
            SuspendMotion();
            openXR.ActionRoute.CancelLocalForMenu();
            return hold;
        } catch {
            --localMenus;
            throw;
        }
    }

    sealed class LocalMenu : IDisposable
    {
        Injector owner;
        internal LocalMenu(Injector owner) { this.owner = owner; }

        public void Dispose()
        {
            var current = owner;
            if (ReferenceEquals(current, null)) return;
            if (Thread.CurrentThread != current.localInputThread)
                throw new InvalidOperationException("Release menu capture on the Unity thread");
            if (current.localMenus == 1) current.LocalMenuReleasedFrame = UnityEngine.Time.frameCount;
            --current.localMenus;
            owner = null;
        }
    }
    void RequireCurrentBindings()
    {
        if (bindingRevoked) throw new InvalidOperationException("OpenXR binding identity revoked. Restart the player.");
    }
    internal bool HasLocalActionOwner() { return !bindingRevoked && localActions && localMenus == 0 && OwnsOpenXR(); }
    internal OpenXRActionRoute RequireLocalActionRoute()
    {
        if (!HasLocalActionOwner() || pumpingXR || openXR == null || openXR.ActionRoute == null)
            throw new InvalidOperationException("No available local OpenXR action owner");
        return openXR.ActionRoute;
    }
    partial void CheckLocalActionOwner()
    {
        RequireCurrentBindings();
        if (localActions) openXR.ActionRoute.CheckLocalOwner();
    }
    partial void DeliverPairedActions(OpenXRD3D11Scheduler.Pass pass)
    {
        if (motion.Enabled && pass != OpenXRD3D11Scheduler.Pass.Submitted) SuspendMotion();
        if (!pairedActions) return;
        RequireCurrentBindings();
        if (pass == OpenXRD3D11Scheduler.Pass.Submitted) openXR.ActionRoute.Commit(openXR.LastScheduled);
        else if (pass != OpenXRD3D11Scheduler.Pass.Pending)
            openXR.ActionRoute.Revoke(pass == OpenXRD3D11Scheduler.Pass.Tick);
    }
    partial void ClosePairedActions(bool replacing)
    {
        if (!replacing && unsubscribeBinding != null) {
            unsubscribeBinding();
            unsubscribeBinding = null;
        }
        if (!pairedActions || openXR == null || openXR.ActionRoute == null) return;
        try { openXR.ActionRoute.Close(); }
        catch (Exception failure)
        {
            if (replacing) throw;
            Logger.LogError("OpenXR action cleanup failed. " + failure);
        }
    }
}
