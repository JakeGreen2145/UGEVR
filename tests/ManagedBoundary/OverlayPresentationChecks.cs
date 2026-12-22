using System;
using UnityEngine;
using Ugevr;

internal static class OverlayPresentationChecks
{
    public static void Run(Action<bool,string> check)
    {
        CheckMultiRootOpacity(check);
        CheckRestorationContinuesAfterAlphaFailure(check);
        var head=new RigidPose(new Position(0,0,0),Orientation.Identity);
        var moved=new RigidPose(new Position(.35,.1,0),Orientation.Yaw(.18));
        var fixedPanel=new OverlayPanelPlacement(OverlayPanelFollow.Fixed);
        var followPanel=new OverlayPanelPlacement(OverlayPanelFollow.HeadFollow);
        check(fixedPanel.Select(1,1,head).Position.Equals(head.Position),"first fixed sample anchors");
        var locked=fixedPanel.Select(1,1,moved);
        check(locked.Position.Equals(head.Position) && locked.Rotation.Equals(head.Rotation),
            "authored head translation and yaw do not move a fixed panel");
        var following=followPanel.Select(1,1,moved);
        check(following.Position.Equals(moved.Position) && following.Rotation.Equals(moved.Rotation),
            "head-follow uses the current head translation and yaw");
        check(fixedPanel.Select(1,2,moved).Position.Equals(moved.Position),"new camera reanchors");
        check(fixedPanel.Select(2,2,head).Position.Equals(head.Position),"new generation reanchors");
        fixedPanel.Clear();
        check(fixedPanel.Select(2,2,moved).Position.Equals(moved.Position),"absent HUD retires the anchor");

        var camera=new Camera {nearClipPlane=.05f,farClipPlane=100};
        var root=new RectTransform {sizeDelta=new Vector2(800,500),pivot=new Vector2(.5f,.5f),
            localScale=new Vector3(1,1,1),localRotation=new Quaternion(0,0,0,1)};
        var legacyGroup=new Component();
        check(OverlayOpacityLease.IsGroupActive(legacyGroup),"legacy group follows its active host");
        legacyGroup.gameObject.activeInHierarchy=false;
        check(!OverlayOpacityLease.IsGroupActive(legacyGroup),"legacy inactive host refuses opacity");
        var screenGroup=new CanvasGroup {alpha=.8f};
        screenGroup.isActiveAndEnabled=false;
        check(!OverlayOpacityLease.IsGroupActive(screenGroup),"disabled group refuses opacity on active host");
        screenGroup.isActiveAndEnabled=true;
        var worldGroup=new CanvasGroup {alpha=.6f};
        var hud=new Canvas {Rects=new[]{root}, renderMode=RenderMode.ScreenSpaceOverlay,
            AttachedComponents=new Component[]{screenGroup},CanvasGroups=new[]{screenGroup}};
        var world=new Canvas {renderMode=RenderMode.WorldSpace,AttachedComponents=new Component[]{worldGroup}};
        var desktopPosition=root.position;
        Canvas.Instances.Clear();
        Canvas.Instances.Add(hud);
        Canvas.Instances.Add(world);
        try
        {
            Vector3 Present(RigidPose selected,float opacity)
            {
                using(var scope=new OverlayCanvasScope(camera,1,2,false))
                {
                    check(scope.SelectedCount==1,"world-space UI stays outside the borrowed inventory");
                    scope.SetCommonHead(selected);
                    scope.UseOpacity(opacity);
                    scope.ApplyEye(0);
                    float alpha=.8f*opacity;
                    check(screenGroup.alpha==alpha && worldGroup.alpha==.6f,
                        "opacity multiplies only the captured root alpha");
                    var first=root.position;
                    scope.ApplyEye(1);
                    scope.ValidateInactiveCanvases("fixture second eye");
                    check(screenGroup.alpha==alpha && root.position.Equals(first),
                        "both eyes get the same pose and a single opacity multiplication");
                    return first;
                }
            }

            var original=Present(head,1);
            var fixedMoved=Present(locked,.5f);
            var followMoved=Present(following,0);
            check(original.Equals(fixedMoved) && !original.Equals(followMoved),
                "fixed and following choices drive actual different captured root transforms");
            check(screenGroup.alpha==.8f && worldGroup.alpha==.6f &&
                hud.renderMode==RenderMode.ScreenSpaceOverlay && root.position.Equals(desktopPosition),
                "borrowed alpha and desktop layout restore, world UI stays unchanged");

            using(var scope=new OverlayCanvasScope(camera,1,2,false))
            {
                bool refused=false;
                try {scope.UseOpacity(float.NaN);}
                catch(ArgumentOutOfRangeException) {refused=true;}
                check(refused && screenGroup.alpha==.8f,"invalid opacity does not write a canvas");
            }
            hud.AttachedComponents=Array.Empty<Component>();
            using(var scope=new OverlayCanvasScope(camera,1,2,false))
            {
                bool refused=false;
                try {scope.UseOpacity(.5f);}
                catch(InvalidOperationException error) when(error.Message.Contains("one active root CanvasGroup")) {refused=true;}
                check(refused && hud.renderMode==RenderMode.ScreenSpaceOverlay,
                    "nondefault opacity does not attach missing game components");
            }
            hud.AttachedComponents=new Component[]{screenGroup};
            var bypass=new CanvasGroup {ignoreParentGroups=true};
            hud.CanvasGroups=new[]{screenGroup,bypass};
            using(var scope=new OverlayCanvasScope(camera,1,2,false))
            {
                bool refused=false;
                try {scope.UseOpacity(.5f);}
                catch(InvalidOperationException error) when(error.Message.Contains("inherited-opacity override")) {refused=true;}
                check(refused && screenGroup.alpha==.8f && hud.renderMode==RenderMode.ScreenSpaceOverlay,
                    "root with an inherited-opacity bypass is refused before writing");
            }
            hud.CanvasGroups=new[]{screenGroup};
            using(var scope=new OverlayCanvasScope(camera,1,2,false))
            {
                scope.SetCommonHead(head);
                scope.UseOpacity(.5f);
                scope.ApplyEye();
                screenGroup.alpha=.3f;
                bool refused=false;
                try {scope.ValidateInactiveCanvases("foreign edit");}
                catch(InvalidOperationException error) when(error.Message.Contains("opacity ownership")) {refused=true;}
                scope.Dispose();
                scope.RebuildRestoredGeometry();
                check(refused && scope.RestorationConflicts>0 && screenGroup.alpha==.3f &&
                    hud.renderMode==RenderMode.ScreenSpaceOverlay,"foreign alpha is preserved and pair refused");
            }
        }
        finally {Canvas.Instances.Clear();}
    }

    static void CheckMultiRootOpacity(Action<bool,string> check)
    {
        Canvas Root(CanvasGroup group) => new Canvas {
            renderMode=RenderMode.ScreenSpaceOverlay,
            AttachedComponents=new Component[]{group},CanvasGroups=new[]{group}
        };
        var first=new CanvasGroup {alpha=.8f};
        var second=new CanvasGroup {alpha=.6f};
        var roots=new[]{Root(first),Root(second)};
        var conflicts=new System.Collections.Generic.List<string>();
        var lease=new OverlayOpacityLease(roots,.5f);
        lease.Apply();
        lease.VerifyApplied();
        check(first.alpha==.4f && second.alpha==.3f,
            "each borrowed root multiplies its own original alpha");
        lease.Restore(conflicts.Add);
        lease.VerifyRestored();
        check(conflicts.Count==0 && first.alpha==.8f && second.alpha==.6f,
            "both borrowed roots restore their distinct authored alpha");

        void FailSecondRoot(OverlayOpacityLease attempt)
        {
            bool refused=false;
            try {attempt.Apply();}
            catch(InvalidOperationException error) when(error.Message=="fixture alpha setter failed") {refused=true;}
            check(refused && !attempt.Applied && second.alpha==.6f,
                "failure on the second root never establishes an active opacity lease");
        }

        lease=new OverlayOpacityLease(roots,.5f);
        second.AlphaSetter=value => {throw new InvalidOperationException("fixture alpha setter failed");};
        FailSecondRoot(lease);
        check(first.alpha==.4f,"first root was written before the second setter failed");
        lease.Restore(conflicts.Add);
        check(conflicts.Count==0 && first.alpha==.8f && second.alpha==.6f,
            "partial apply restores the first write without retrying the failing setter");

        lease=new OverlayOpacityLease(roots,0);
        second.AlphaSetter=value =>
        {
            first.alpha=.25f;
            throw new InvalidOperationException("fixture alpha setter failed");
        };
        FailSecondRoot(lease);
        lease.Restore(conflicts.Add);
        check(conflicts.Count==1 && conflicts[0].Contains("current opacity preserved") &&
            first.alpha==.25f && second.alpha==.6f,
            "partial apply preserves a callback's newer opacity and reports the conflict");
    }
    static void CheckRestorationContinuesAfterAlphaFailure(Action<bool,string> check)
    {
        Canvas Root(CanvasGroup group) => new Canvas {
            renderMode=RenderMode.ScreenSpaceOverlay,
            Rects=new[]{new RectTransform {
                sizeDelta=new Vector2(800,500), pivot=new Vector2(.5f,.5f),
                localScale=new Vector3(1,1,1), localRotation=new Quaternion(0,0,0,1)
            }},
            AttachedComponents=new Component[]{group}, CanvasGroups=new[]{group}
        };

        var firstGroup=new CanvasGroup {alpha=.8f};
        var secondGroup=new CanvasGroup {alpha=.6f};
        var first=Root(firstGroup);
        var second=Root(secondGroup);
        Canvas.Instances.Add(first);
        Canvas.Instances.Add(second);
        try
        {
            var camera=new Camera {cullingMask=7};
            using(var scope=new OverlayCanvasScope(camera,1,2,false))
            {
                scope.SetCommonHead(new RigidPose(new Position(0,0,0),Orientation.Identity));
                scope.UseOpacity(.5f);
                scope.ApplyEye(0);
                scope.ApplyEye(1);
                check(firstGroup.alpha==.4f && secondGroup.alpha==.3f,
                    "both roots are borrowed before cleanup");
                int attempts=0;
                firstGroup.AlphaSetter=value =>
                {
                    attempts++;
                    throw new InvalidOperationException("fixture alpha restore failed");
                };
                scope.Dispose();
                scope.RebuildRestoredGeometry();
                check(attempts==1 && firstGroup.alpha==.4f && secondGroup.alpha==.6f,
                    "failed first restore is reported once and does not strand the second root");
                check(scope.RestorationConflicts>0 && scope.RestorationError.Contains("fixture alpha restore failed") &&
                    first.renderMode==RenderMode.ScreenSpaceOverlay && second.renderMode==RenderMode.ScreenSpaceOverlay &&
                    camera.cullingMask==7,"cleanup reports alpha failure and restores Canvas and camera routing");
            }
        }
        finally
        {
            Canvas.Instances.Remove(first);
            Canvas.Instances.Remove(second);
        }
    }

}
