using System;
using System.Globalization;
using Ugevr;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed partial class LocalInputProbe
{
    static readonly double[] VectorAxes = {0,-1,1,0,1,1,1,1,0,.5,0,1};
    bool vectorMode;
    OpenXRLocalDelivery vectorDelivery;

    sealed class VectorRecipient : IOpenXRLocalPlayer
    {
        readonly LocalInputProbe probe;
        internal VectorRecipient(LocalInputProbe probe) { this.probe=probe; }

        public bool AcceptOpenXR(OpenXRLocalEvent input)
        {
            Debug.Log(String.Format(CultureInfo.InvariantCulture,
                "LOCAL_VECTOR route frame={0} phase={1} x={2:R} west={3} confirm={4} shifted={5}",
                input.Frame,input.Phase,input.MoveX,input.West,input.Confirm,input.DpadShifted));
            if (input.Phase!=OpenXRLocalPhase.Cancelled)
                probe.backend.QueueDual(input.Confirm,input.MoveX,input.MoveY,input.LookX,input.LookY,
                    south:input.Confirm);
            return true;
        }
    }

    void StepVector()
    {
        int step=phase++;
        if (step<3) { AdmitSample(0); return; }
        if (step==3)
        {
            vectorDelivery=new OpenXRLocalDelivery();
            var recipient=new VectorRecipient(this);
            vectorDelivery.Bind(recipient,()=>true).MapVector(recipient,OpenXRLocalStick.Move,
                OpenXRLocalModifier.West,OpenXRLocalDirection.Right,OpenXRLocalVectorOutput.Confirm);
        }

        // Each assertion observes the prior packet after the ordinary Dynamic update.
        switch (step)
        {
            case 8:
                ExpectBatch(local,0,device,"Interact");
                ExpectValue(0,"Interact",Vector2.right);
                break;
            case 10:
                ExpectBatch(local,1,device,"Release");
                ExpectValue(1,"Release",Vector2.zero);
                ExpectBatch(peer,0,peerPad.deviceId,"Move");
                Require(peer.Receipts[0].Value==Vector2.right,"Peer move changed");
                break;
            case 13:
                ExpectBatch(local,2,device,"Move");
                ExpectValue(2,"Move",new Vector2(.5f,0));
                break;
            case 14:
                ExpectBatch(local,3,device,"Move");
                ExpectValue(3,"Move",Vector2.zero);
                break;
            case 15:
                ExpectBatch(local,4,device,"Interact");
                ExpectValue(4,"Interact",Vector2.right);
                backend.QueueDual(false,0,0,0,0);
                vectorDelivery.Revoke();
                Revoke();
                return;
            case 16:
                Require(local.Receipts.Count==5 && peer.Receipts.Count==1,"Vector cleanup leaked input");
                Finish(null);
                return;
        }

        int expected=step<8?0:step<10?1:step<13?2:step==13?3:4;
        Require(local.Receipts.Count==expected && peer.Receipts.Count==(step<10?0:1),"Unexpected vector action");
        SetReceiptPhase();
        if (step==9) InputSystem.QueueStateEvent(peerPad,new GamepadState {leftStick=Vector2.right});
        int index=step-3;
        bool west=(index>=1 && index<=5) || index==7 || index==11;
        vectorDelivery.Publish(new ActionPair {Generation=1,Number=(ulong)index+1,
            DisplayTime=(index+1)*11000000L,Profile=1,Left=default,Right=default},0,
            new OwnedDualPadState {Pad=new OwnedPadState {ButtonDown=west,X=VectorAxes[index]}});
    }
}
