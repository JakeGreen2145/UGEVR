using System;
using Ugevr;

internal static class RecenterPanelChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var panel=new RecenterPanel();
        var commands=new PoseCommands();
        var origin=new TrackingOrigin();
        var head=new RigidPose(new Position(2,3,4),Orientation.Yaw(Math.PI/2));
        // A +90 degree yaw maps panel right to world -Z.
        var dismiss=new RigidPose(new Position(2,3,3.8),head.Rotation);
        var behind=new RigidPose(new Position(4,3,4),Orientation.Yaw(-Math.PI/2));
        PanelAction Sample(long frame,RigidPose aim,bool down)=>
            panel.Sample(7,2,frame,true,aim,down,10,commands);
        void Begin()
        {
            check(panel.Open(7,2,0,head) && Math.Abs(panel.Anchor.Position.X-3)<1e-8,
                "Fixed panel opens one meter forward");
            Sample(1,head,true);
            check(Sample(2,head,false)==PanelAction.None && !commands.HasShortcut,"Opening release ignored");
            Sample(3,head,true);
        }
        Begin();
        check(Sample(4,head,false)==PanelAction.Recenter && !panel.Visible,"Confirmed press closes panel");
        check(commands.ApplyShortcut(10.15,true,origin,dismiss,out bool keyboard) && !keyboard &&
            origin.Center.Z==3.8 && !commands.HasShortcut,"Recenter uses the latest head exactly once");
        Begin();
        Sample(4,dismiss,true);
        check(Sample(5,head,false)==PanelAction.None && !commands.HasShortcut,"Leaving button cancels capture");
        Sample(6,behind,true);
        check(panel.Hover==PanelAction.None,"Back face refused");
        Sample(7,dismiss,false);
        Sample(8,dismiss,true);
        check(Sample(9,dismiss,false)==PanelAction.Close && !commands.HasShortcut,"Close has no pose effect");
        foreach(var loss in new[]{"focus","generation","pointer","gap","stale","tracking"})
        {
            Begin();
            panel.Sample(loss=="generation"?8:7,loss=="pointer"?3:2,loss=="gap"?5:loss=="stale"?3:4,
                loss!="focus",loss=="tracking"?default:head,false,10,commands);
            check(!panel.Visible && !commands.HasShortcut,"Cancel on "+loss);
        }
        Begin();
        commands.RequestShortcut(9.9,true,true);
        check(Sample(4,head,false)==PanelAction.None && commands.ApplyShortcut(10,true,origin,head,out keyboard)
            && keyboard,"Desktop shortcut wins");
        check(RecenterPanel.AtPixel(399,20)==PanelAction.Recenter && RecenterPanel.AtPixel(400,20)==PanelAction.None &&
            RecenterPanel.AtPixel(420,179)==PanelAction.Close && RecenterPanel.AtPixel(420,180)==PanelAction.None,
            "Half-open pixel edges and dead zone");
    }
}
