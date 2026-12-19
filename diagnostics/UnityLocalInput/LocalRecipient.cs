using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Users;

// A separate action asset and InputUser per recipient. No Gamepad.current reads.
internal sealed class LocalRecipient : IDisposable
{
    internal struct Receipt
    {
        public string Action;
        public int Device, Frame, Phase;
        public uint UpdateCount;
        public InputUpdateType UpdateType;
        public Vector2 Value;
    }

    readonly InputActionAsset asset = ScriptableObject.CreateInstance<InputActionAsset>();
    InputUser user;
    bool accepting;
    public readonly List<Receipt> Receipts = new List<Receipt>();
    public int Phase { get; set; }
    public int UserId { get { return checked((int)user.id); } }

    public LocalRecipient(string scheme)
    {
        var map = asset.AddActionMap("Gameplay");
        asset.AddControlScheme(scheme).WithRequiredDevice("<Gamepad>");
        Bind(map, "Move", "leftStick", scheme, true);
        Bind(map, "Look", "rightStick", scheme, true);
        Bind(map, "Throttle", "rightTrigger", scheme);
        Bind(map, "Interact", "buttonWest", scheme, interaction: "press(behavior=0)");
        Bind(map, "Release", "buttonSouth", scheme, interaction: "press(behavior=1)");
    }

    void Bind(InputActionMap map, string name, string control, string scheme,
        bool vector = false, string interaction = null)
    {
        var action = map.AddAction(name, interaction == null ? InputActionType.PassThrough : InputActionType.Button);
        action.AddBinding("<Gamepad>/" + control, interactions: interaction).WithGroup(scheme);
        action.performed += context =>
        {
            if (!accepting) return;
            Receipts.Add(new Receipt
            {
                Action = name,
                Device = context.control.device.deviceId,
                Frame = Time.frameCount,
                UpdateCount = InputState.updateCount,
                Phase = Phase,
                UpdateType = InputState.currentUpdateType,
                Value = vector ? context.ReadValue<Vector2>() : new Vector2(context.ReadValue<float>(), 0)
            });
        };
    }

    public void Pair(Gamepad pad, string scheme)
    {
        if (user.valid || pad == null || InputUser.FindUserPairedToDevice(pad).HasValue)
            throw new InvalidOperationException("Recipient or device already paired");
        user = InputUser.PerformPairingWithDevice(pad);
        user.AssociateActionsWithUser(asset);
        user.ActivateControlScheme(scheme);
        if (!user.controlScheme.HasValue || user.controlScheme.Value.name != scheme ||
            user.hasMissingRequiredDevices || user.pairedDevices.Count != 1 || user.pairedDevices[0] != pad)
            throw new InvalidOperationException("Explicit pairing or scheme failed");
        foreach (var action in asset)
            if (action.controls.Count != 1 || action.controls[0].device != pad)
                throw new InvalidOperationException("Action resolved outside its paired device");
        accepting = true;
        asset.Enable();
    }

    public void Revoke()
    {
        accepting = false;
        asset.Disable();
        if (user.valid) user.UnpairDevicesAndRemoveUser();
        user = default(InputUser);
    }

    public void SetMotorSpeeds(float low, float high)
    {
        if (!accepting || !user.valid || user.pairedDevices.Count != 1 ||
            !(user.pairedDevices[0] is Gamepad pad) || !pad.added)
            throw new InvalidOperationException("No paired gamepad for recipient feedback");
        pad.SetMotorSpeeds(low, high);
    }

    public void Dispose()
    {
        Revoke();
        UnityEngine.Object.Destroy(asset);
    }
}
