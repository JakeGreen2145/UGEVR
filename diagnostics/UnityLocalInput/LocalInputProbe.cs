using System;
using System.Globalization;
using Ugevr;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed partial class LocalInputProbe : MonoBehaviour
{
    public const string DisabledNativeLayout = "UGEVRNoNativeDeviceLayout";
    const string LocalScheme = "OwnedGamepad";
    const string PeerScheme = "PeerGamepad";
    LocalRecipient local, peer;
    PublicOwnedGamepad backend;
    Gamepad peerPad;
    int phase, dynamicUpdates, neutralSamples, firstDevice, firstUser, device;
    uint lastDynamicUpdate;
    float deadline;
    bool active, reported, feedbackMode;

    void Start()
    {
        var args = Environment.GetCommandLineArgs();
        bool inputMode = Array.IndexOf(args, "-ugevr-local-input") >= 0;
        feedbackMode = Array.IndexOf(args, "-ugevr-local-feedback") >= 0;
        vectorMode = Array.IndexOf(args, "-ugevr-local-vector") >= 0;
        if (!inputMode && !feedbackMode && !vectorMode) return;
        active = true;
        deadline = Time.realtimeSinceStartup + 10;
        try
        {
            Require(!(inputMode && feedbackMode) && (!vectorMode || inputMode), "Choose one local fixture mode");
            var settings = InputSystem.settings;
            Require(settings.updateMode == InputSettings.UpdateMode.ProcessEventsInDynamicUpdate &&
                settings.supportedDevices.Count == 1 && settings.supportedDevices[0] == DisabledNativeLayout &&
                settings.defaultDeadzoneMin == .125f && settings.defaultDeadzoneMax == .875f,
                "Missing pinned input settings");
            InputSystem.onAfterUpdate += AfterInput;
            local = new LocalRecipient(LocalScheme);
            peer = new LocalRecipient(PeerScheme);
            peerPad = InputSystem.AddDevice<Gamepad>();
            peer.Pair(peerPad, PeerScheme);
        }
        catch (Exception error) { Finish(error); }
    }

    void AfterInput()
    {
        if (InputState.currentUpdateType != InputUpdateType.Dynamic) return;
        dynamicUpdates++;
        lastDynamicUpdate = InputState.updateCount;
    }

    void Update()
    {
        if (!active) return;
        try
        {
            Require(Time.realtimeSinceStartup < deadline, "Timed out waiting for fixture input phases");
            if (dynamicUpdates == 0) return;
            Require(!local.CallbackFault && !peer.CallbackFault, "Invalid performed callback");
            Require(dynamicUpdates == 1, "Expected exactly one normal Dynamic input update");
            dynamicUpdates = 0;
            if (feedbackMode) StepFeedback();
            else if (vectorMode) StepVector();
            else Step();
        }
        catch (Exception error) { Finish(error); }
    }

    void StepFeedback()
    {
        if (phase++ < 3)
        {
            AdmitSample(0);
            return;
        }
        using (var check = new LocalFeedbackCheck(backend, local, peer, peerPad, device))
            check.Run();
        Require(local.Receipts.Count == 0 && peer.Receipts.Count == 0, "Feedback triggered a gameplay action");
        Finish(null);
    }

    void Step()
    {
        switch (phase++)
        {
            case 0:
                AdmitSample(.4);
                Require(backend == null, "Held source admitted");
                break;
            case 1:
            case 2:
            case 3:
                AdmitSample(0);
                break;
            case 4:
                Require(local.Receipts.Count == 0 && peer.Receipts.Count == 0, "Admission generated an action");
                firstDevice = device;
                firstUser = local.UserId;
                SetReceiptPhase();
                QueueHeld();
                break;
            case 5:
                ExpectHeld(0);
                Require(peer.Receipts.Count == 0, "Owned packet reached peer");
                SetReceiptPhase();
                QueueHeld();
                break;
            case 6:
                Require(local.Receipts.Count == 4, "Repeated state produced another action");
                SetReceiptPhase();
                InputSystem.QueueStateEvent(peerPad, new GamepadState { leftStick = Vector2.right });
                backend.QueueDual(false, 0, 0, 0, 0);
                break;
            case 7:
                ExpectBatch(local, 4, device, "Move", "Look", "Throttle", "Release");
                ExpectValue(4, "Move", Vector2.zero);
                ExpectValue(4, "Look", Vector2.zero);
                ExpectValue(4, "Throttle", Vector2.zero);
                ExpectBatch(peer, 0, peerPad.deviceId, "Move");
                Require(peer.Receipts[0].Value == Vector2.right, "Peer state was altered");
                SetReceiptPhase();
                QueueHeld();
                break;
            case 8:
                ExpectHeld(8);
                // Source loss is delivered before the next engine phase. The
                // normal release is already queued but must never be consumed.
                backend.QueueDual(false, 0, 0, 0, 0);
                Revoke();
                break;
            case 9:
                Require(local.Receipts.Count == 12 && peer.Receipts.Count == 1, "Revocation leaked an action");
                Require(InputSystem.GetDeviceById(firstDevice) == null, "Old device survived source loss");
                AdmitSample(.4);
                Require(backend == null, "Held source re-admitted");
                break;
            case 10:
            case 11:
            case 12:
                AdmitSample(0);
                break;
            case 13:
                Require(local.Receipts.Count == 12 && device != firstDevice && local.UserId != firstUser,
                    "Fresh recipient replayed old input or reused its pairing");
                SetReceiptPhase();
                QueueHeld();
                break;
            case 14:
                ExpectHeld(12);
                Revoke();
                break;
            case 15:
                Require(local.Receipts.Count == 16 && peer.Receipts.Count == 1, "Final cleanup leaked input");
                Finish(null);
                break;
        }
    }

    void AdmitSample(double scriptedTrigger)
    {
        neutralSamples = scriptedTrigger == 0 ? neutralSamples + 1 : 0;
        if (neutralSamples < 3)
        {
            Require(backend == null, "Device created before three neutral phases");
            return;
        }
        backend = new PublicOwnedGamepad(typeof(Gamepad).Assembly, false, "UGEVRLocalInput",
            OwnedGamepadButton.West, true, true, true, true);
        backend.Add(preferOwned: true);
        device = backend.FeedbackDeviceId;
        var pad = InputSystem.GetDeviceById(device) as Gamepad;
        Require(pad != null && pad != peerPad && device > 0, "Owned device unavailable");
        var state = backend.ReadDual();
        Require(state.Pad.Added && state.Pad.Enabled && state.Pad.Current &&
            !state.Pad.ButtonDown && !state.SouthDown && state.RightTrigger == 0 &&
            state.Pad.X == 0 && state.Pad.Y == 0 && state.LookX == 0 && state.LookY == 0,
            "Owned device did not start neutral");
        local.Pair(pad, LocalScheme);
        Require(local.UserId != peer.UserId, "Pairing shared with peer");
        Debug.LogFormat("LOCAL_INPUT paired user={0} device={1} peerUser={2} peerDevice={3} scheme={4}",
            local.UserId, device, peer.UserId, peerPad.deviceId, LocalScheme);
    }

    void SetReceiptPhase()
    {
        local.Phase = peer.Phase = phase;
    }

    void QueueHeld()
    {
        backend.QueueDual(true, .5, 0, 0, -.5, south: true, rightTrigger: .4);
    }

    void ExpectHeld(int offset)
    {
        ExpectBatch(local, offset, device, "Move", "Look", "Throttle", "Interact");
        ExpectValue(offset, "Move", new Vector2(.5f, 0));
        ExpectValue(offset, "Look", new Vector2(0, -.5f));
        ExpectValue(offset, "Throttle", new Vector2(.4f, 0));
        ExpectValue(offset, "Interact", Vector2.right);
    }

    void ExpectValue(int offset, string action, Vector2 value)
    {
        for (int i = offset; i < local.Receipts.Count; i++)
            if (local.Receipts[i].Action == action)
                Require(Vector2.Distance(local.Receipts[i].Value, value) < .001f, "Unexpected " + action + " value");
    }

    void ExpectBatch(LocalRecipient recipient, int offset, int id, params string[] actions)
    {
        Require(recipient.Receipts.Count == offset + actions.Length, "Unexpected action count in phase " + phase);
        for (int i = offset; i < recipient.Receipts.Count; i++)
        {
            var row = recipient.Receipts[i];
            Require(row.User == recipient.UserId && row.Frame == Time.frameCount && row.Device == id && row.UpdateType == InputUpdateType.Dynamic &&
                row.Phase == recipient.Phase && row.UpdateCount == lastDynamicUpdate, "Wrong recipient or input phase");
            Debug.Log(String.Format(CultureInfo.InvariantCulture, "LOCAL_INPUT receipt user={0} device={1} phase={2} frame={3} update={4} updateCount={5} action={6} x={7:R} y={8:R}",
                recipient.UserId, row.Device, row.Phase, row.Frame, row.UpdateType, row.UpdateCount,
                row.Action, row.Value.x, row.Value.y));
        }
        foreach (string action in actions)
        {
            int count = 0;
            for (int i = offset; i < recipient.Receipts.Count; i++)
                if (recipient.Receipts[i].Action == action) count++;
            Require(count == 1, "Expected one " + action + " in phase " + phase);
        }
    }

    void Revoke()
    {
        local?.Revoke();
        if (backend == null) return;
        if (backend.NeedsCleanup) backend.Remove();
        Require(backend.CleanupConfirmed, backend.CleanupStatus);
        Debug.Log("LOCAL_INPUT revoked " + backend.CleanupStatus);
        backend = null;
        neutralSamples = 0;
    }

    void Finish(Exception error)
    {
        if (reported) return;
        reported = true;
        active = false;
        InputSystem.onAfterUpdate -= AfterInput;
        try { vectorDelivery?.Close(); Revoke(); }
        catch (Exception cleanup) { Debug.LogException(cleanup); if (error == null) error = cleanup; }
        try
        {
            local?.Dispose();
            peer?.Dispose();
            if (peerPad != null && peerPad.added) InputSystem.RemoveDevice(peerPad);
            Require(local?.CallbackFault != true && peer?.CallbackFault != true, "Late or rejected performed callback");
        }
        catch (Exception cleanup) { Debug.LogException(cleanup); if (error == null) error = cleanup; }
        if (error == null) Debug.Log(feedbackMode ? "LOCAL_FEEDBACK passed" : vectorMode ?
            "LOCAL_VECTOR passed" : "LOCAL_INPUT passed local=16 peer=1 dynamic=true");
        else Debug.LogException(error);
        Application.Quit(error == null ? 0 : 1);
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
