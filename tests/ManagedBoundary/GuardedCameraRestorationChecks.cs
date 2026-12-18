using System;
using System.IO;
using System.Text;
using Ugevr;
using UnityEngine;

static class GuardedCameraRestorationChecks
{
    // This controlled native boundary exposes a biased world setter, exceptions
    // and callback interference. It does not emulate Unity's native transform math.
    sealed class NativeTransform : Transform
    {
        public Vector3 Local=new Vector3(1,2,3);
        public Quaternion Rotation=new Quaternion(0,0,0,1);
        public int WorldWrites,LocalWrites,LocalRotationWrites;
        public bool ThrowRotation,ThrowQuery,QuantizedWorld;
        public Action AfterLocalWrite;
        public Quaternion? RotationReadback;
        public Quaternion? InitialWorldRotation,RestoredWorldRotation;
        public NativeTransform()
        {
            localScale=lossyScale=new Vector3(1,1,1);
            var a=new float[16];a[0]=a[5]=a[10]=a[15]=1;
            localToWorldMatrix=worldToLocalMatrix=new Matrix4x4 {Elements=a};
        }
        public override Vector3 position {get {if(ThrowQuery)throw new InvalidOperationException("native query");return QuantizedWorld?new Vector3((float)Math.Round(Local.x,2),(float)Math.Round(Local.y,2),(float)Math.Round(Local.z,2)):Local;}set {++WorldWrites;Local=new Vector3(value.x,value.y,value.z+.00005f);}}
        public override Quaternion rotation
        {
            get {return (LocalRotationWrites>0 ? RestoredWorldRotation : InitialWorldRotation)??Rotation;}
            set {InitialWorldRotation=null;Rotation=value;}
        }
        public override Vector3 localPosition {get {return Local;}set {++LocalWrites;Local=value;if(AfterLocalWrite!=null)AfterLocalWrite();}}
        public override Quaternion localRotation {get {return Rotation;}set {++LocalRotationWrites;if(ThrowRotation)throw new InvalidOperationException("native setter");Rotation=RotationReadback??value;}}
    }
    sealed class Borrow
    {
        public readonly NativeTransform Child=new NativeTransform(),Parent=new NativeTransform();
        public readonly Camera Camera;
        public readonly CameraState Scope;
        public Borrow(bool root=false,bool quantizedWorld=false,Quaternion? savedRotation=null,Quaternion? parentRotation=null,Quaternion? initialWorld=null)
        {
            if(savedRotation.HasValue)Child.Rotation=savedRotation.Value;
            if(parentRotation.HasValue)Parent.Rotation=parentRotation.Value;
            Child.InitialWorldRotation=initialWorld;
            Child.QuantizedWorld=quantizedWorld;
            Child.parent=root?null:Parent;
            Camera=new Camera {transform=Child,rect=new Rect {x=.1f},cullingMask=17,useOcclusionCulling=true,backgroundColor=new Color {r=.2f,a=1},clearFlags=CameraClearFlags.Skybox};
            Camera.projectionMatrix=new Matrix4x4 {Marker=31};Camera.worldToCameraMatrix=new Matrix4x4 {Marker=41};
            Scope=new CameraState(Camera,null,CameraTransformRestoration.GuardedLocal);
            Child.position=new Vector3(9,8,7);Child.rotation=new Quaternion(0,0,0,1);Scope.RecordOwnedEyePose();
            Camera.targetTexture=new RenderTexture();Camera.rect=new Rect {x=.8f};Camera.cullingMask=5;Camera.useOcclusionCulling=false;Camera.backgroundColor=new Color();Camera.clearFlags=CameraClearFlags.Nothing;
            Camera.projectionMatrix=new Matrix4x4 {Marker=99};Camera.worldToCameraMatrix=new Matrix4x4 {Marker=98};
        }
    }
    static string Dispose(Borrow b)
    {try {b.Scope.Dispose();return null;}catch(InvalidOperationException error){return error.Message;}}
    static void OtherFields(Action<bool,string> check,Borrow b)
    {
        check(b.Camera.targetTexture==null&&b.Camera.rect.x==.1f&&b.Camera.cullingMask==17&&b.Camera.useOcclusionCulling,"Conflict/exception still restores target, viewport, mask and occlusion independently");
        check(b.Camera.backgroundColor.r==.2f&&b.Camera.clearFlags==CameraClearFlags.Skybox&&b.Camera.projectionMatrix.Marker==31&&b.Camera.worldToCameraMatrix.Marker==41,"Conflict/exception still restores background, clear flags, projection and view");
    }
    public static void Run(Action<bool,string> check)
    {
        check(CameraLocalRestoration.Parse("guarded-local")==CameraTransformRestoration.GuardedLocal,"Guarded restoration is an explicit independent selection");
        var original=new Quaternion(-.44045624f,0,0,.89777404f);
        var normalized=new Quaternion(-.44045627f,0,0,.8977741f);
        var roundtrip=new Borrow(savedRotation:original);
        roundtrip.Child.RotationReadback=normalized;
        check(Dispose(roundtrip)==null&&roundtrip.Scope.CachedLocalRestoration.ToPrivateYaml().Contains("local_rotation_normalized: true"),
            "Recognize the normalized local rotation returned by the Outer Wilds camera setter");
        var singlePrecision=new Borrow(savedRotation:new Quaternion(-.430919945f,0,0,.902390122f));
        singlePrecision.Child.RotationReadback=new Quaternion(-.430919975f,0,0,.902390182f);
        check(Dispose(singlePrecision)==null,"Recognize single-precision normalization when a double norm rounds differently");
        var roundedProducts=new Borrow(savedRotation:new Quaternion(-.0767842233181f,0,0,.99704772234f));
        roundedProducts.Child.RotationReadback=new Quaternion(-.07678423076868f,0,0,.99704778194427f);
        check(Dispose(roundedProducts)==null,"Normalize after rounding the individual squared components to binary32");
        // Firewatch backpack animation. The world rotation stayed identical
        // while local x and z changed by one binary32 step each.
        var pickup=new Quaternion(.02786505036f,.002245768206f,-.00174953509122f,.99960762262f);
        var adjacent=new Quaternion(.0278650522232f,pickup.y,-.00174953520764f,pickup.w);
        var rounded=new Borrow(savedRotation:pickup);
        rounded.Child.RestoredWorldRotation=pickup;
        rounded.Child.RotationReadback=adjacent;
        check(Dispose(rounded)==null && rounded.Scope.CachedLocalRestoration.LocalRotationRounded &&
            !rounded.Scope.CachedLocalRestoration.LocalRotationNormalized,"Accept adjacent local readback only after restoring the exact world pose");
        var drift=new Borrow(savedRotation:pickup);
        drift.Child.RestoredWorldRotation=pickup;
        drift.Child.RotationReadback=new Quaternion(pickup.x,pickup.y,-.00174953532405f,pickup.w);
        check(Dispose(drift)!=null,"Reject a second step of local drift even with identical world rotation");
        var changedWorld=new Borrow(savedRotation:pickup);
        changedWorld.Child.RotationReadback=adjacent;
        check(Dispose(changedWorld)!=null,"With an identity parent adjacent local readback requires exact world rotation");
        var parentQ=new Quaternion(.23316051066f,-.40414968133f,.10733275861f,.87794017792f);
        var localQ=new Quaternion(-.0004625165311154f,.041295699775f,.016015164554f,.999018490314f);
        var worldQ=new Quaternion(.2216206938f,-.37128159404f,.13072936237f,.89215701818f);
        foreach(bool extraStep in new[]{false,true})
        {
            var composed=new Borrow(savedRotation:localQ,parentRotation:parentQ,initialWorld:worldQ);
            composed.Child.RotationReadback=new Quaternion(-.000462516560219f,localQ.y,.0160151664168f,localQ.w);
            composed.Child.RestoredWorldRotation=new Quaternion(worldQ.x,worldQ.y,extraStep ? .13072939217f : .13072937727f,worldQ.w);
            check((Dispose(composed)==null)==!extraStep,"Rotated parent permits one step of world readback rounding and rejects two");
        }
        // Firewatch loading the truck. Both local X/Z and composed world
        // X/Z changed by two steps. Reject drift without corroboration.
        var truckParent=new Quaternion(0,-.99997437000274658f,0,.0071625709533691406f);
        var truckLocal=new Quaternion(.11805181950330734f,9.2960195615887642E-05f,-.0061706807464361191f,.99298834800720215f);
        var truckWorld=new Quaternion(.00701607670634985f,-.99296224117279053f,.11800459772348404f,.0072053070180118084f);
        foreach(string scenario in new[]{"captured","saved_mismatch","result_mismatch","extra_step"})
        {
            var initial=truckWorld;
            if(scenario=="saved_mismatch")initial.w+=5e-10f;
            var truck=new Borrow(savedRotation:truckLocal,parentRotation:truckParent,initialWorld:initial);
            truck.Child.RotationReadback=new Quaternion(.11805180460214615f,truckLocal.y,
                scenario=="extra_step"?-.00617067935f:-.0061706798151135445f,truckLocal.w);
            truck.Child.RestoredWorldRotation=new Quaternion(.0070160757750272751f,truckWorld.y,
                scenario=="result_mismatch"?.11800459027f:.11800458282232285f,truckWorld.w);
            check((Dispose(truck)==null)==(scenario=="captured"),"Two-step camera readback requires exact parent composition: "+scenario);
        }
        var secondTruck=new Borrow(savedRotation:new Quaternion(.12408428639173508f,.0099254464730620384f,-.0088482685387134552f,.99218267202377319f),
            parentRotation:truckParent,initialWorld:new Quaternion(.00973680429160595f,-.99208611249923706f,.12401773035526276f,.017031770199537277f));
        secondTruck.Child.RotationReadback=new Quaternion(.12408427149057388f,.0099254464730620384f,-.00884826760739088f,.99218267202377319f);
        secondTruck.Child.RestoredWorldRotation=new Quaternion(.0097368024289608f,-.99208611249923706f,.12401771545410156f,.017031770199537277f);
        check(Dispose(secondTruck)==null,"Truck animation requires binary32 rounding of quaternion products before addition");
        var liftParent=new Quaternion(.24737679958f,-.28402903676f,.07610534877f,.92322278023f);
        var liftLocal=new Quaternion(-1.3141541785444133E-05f,-.00537211448f,.00125970947556f,.99998486042f);
        var liftWorld=new Quaternion(.24741198123f,-.28929701447f,.075934514403f,.92159044743f);
        foreach(bool mismatch in new[]{false,true})
        {
            var world=liftWorld;
            if(mismatch)world.x+=.000001f;
            var lift=new Borrow(savedRotation:liftLocal,parentRotation:liftParent,initialWorld:world);
            lift.Child.RotationReadback=new Quaternion(-1.3141539966454729E-05f,liftLocal.y,.00125970935915f,liftLocal.w);
            lift.Child.RestoredWorldRotation=world;
            check((Dispose(lift)==null)==!mismatch,"Unchanged world and composed rotation still require nearby products");
        }
        var changed=new Borrow(savedRotation:original);
        changed.Child.RotationReadback=new Quaternion(normalized.x,0,0,original.w);
        check(Dispose(changed)=="Guarded camera restoration failed: saved_local_pose_not_retained",
            "A one-component change that is not normalization still refuses submission");
        var foreignRotation=new Borrow();
        foreignRotation.Child.Rotation=original;
        foreignRotation.Scope.RecordOwnedEyePose();
        foreignRotation.Child.Rotation=normalized;
        check(Dispose(foreignRotation)!=null&&foreignRotation.Child.LocalWrites==0,
            "Even normalized foreign rotation before restoration prevents a write");
        foreach(bool root in new[]{false,true})
        {
            var b=new Borrow(root);int world=b.Child.WorldWrites;
            check(Dispose(b)==null&&b.Child.Local.x==1&&b.Child.Local.y==2&&b.Child.Local.z==3&&b.Child.WorldWrites==world,"Stable parent or root camera restores exact canonical local pose without biased world setter");
            OtherFields(check,b);int local=b.Child.LocalWrites;b.Child.Local.x=101;b.Scope.Dispose();check(b.Child.LocalWrites==local&&b.Child.Local.x==101,"Completed guarded Dispose preserves later game changes");
        }
        foreach(string fault in new[]{"parent_replaced","parent_destroyed","parent_moved","scale","foreign_position","tiny_foreign_position","foreign_rotation","transform_replaced","query"})
        {
            var b=new Borrow();
            if(fault=="parent_replaced")b.Child.parent=new NativeTransform();
            if(fault=="parent_destroyed")UnityEngine.Object.Destroy(b.Parent);
            if(fault=="parent_moved")b.Parent.Local.x+=1;
            if(fault=="scale")b.Child.localScale=new Vector3(2,1,1);
            if(fault=="foreign_position")b.Child.Local.x+=1;
            if(fault=="tiny_foreign_position")b.Child.Local.z+=.000001f;
            if(fault=="foreign_rotation")b.Child.Rotation.w=-1;
            if(fault=="transform_replaced")b.Camera.transform=new NativeTransform();
            if(fault=="query")b.Child.ThrowQuery=true;
            int world=b.Child.WorldWrites,local=b.Child.LocalWrites;Vector3 foreign=b.Child.Local;
            string error=Dispose(b);
            check(error!=null&&error.StartsWith("Guarded camera restoration failed:")&&b.Child.WorldWrites==world&&b.Child.LocalWrites==local&&b.Child.Local.x==foreign.x&&b.Child.Local.z==foreign.z,"Guarded refusal preserves foreign pose with zero corrective writes: "+fault);
            OtherFields(check,b);
            b.Scope.Dispose();check(b.Child.WorldWrites==world&&b.Child.LocalWrites==local,"Refused Dispose is idempotent: "+fault);
        }
        var missing=new Borrow();var unowned=new CameraState(missing.Camera,null,CameraTransformRestoration.GuardedLocal);
        bool missingThrew=false;try {unowned.Dispose();}catch(InvalidOperationException){missingThrew=true;}check(missingThrew,"Missing effective eye ownership cannot authorize local restoration");Dispose(missing);
        var quantized=new Borrow(quantizedWorld:true);Vector3 worldBefore=quantized.Child.position;quantized.Child.Local.z+=.000001f;
        check(quantized.Child.position.z==worldBefore.z,"Controlled local foreign change is hidden by unchanged world readback");
        check(Dispose(quantized).Contains("owned_eye_local_pose_changed")&&quantized.Child.LocalWrites==0&&quantized.Child.WorldWrites==1,"Raw local ownership independently prevents overwriting foreign pose hidden by world quantization");OtherFields(check,quantized);
        var destroyed=new Borrow();UnityEngine.Object.Destroy(destroyed.Camera);check(Dispose(destroyed)!=null&&destroyed.Child.LocalWrites==0,"Destroyed camera refuses pair completion rather than silently succeeding");
        var partial=new Borrow();partial.Child.ThrowRotation=true;check(Dispose(partial)!=null&&partial.Child.Local.z==3,"Partial local setter failure throws without a world fallback");OtherFields(check,partial);
        var targetFailure=new Borrow();targetFailure.Camera.TargetSetter=value=>{if(value==null)throw new InvalidOperationException("target setter");};
        check(Dispose(targetFailure)!=null&&targetFailure.Child.Local.z==3&&targetFailure.Camera.rect.x==.1f&&targetFailure.Camera.projectionMatrix.Marker==31&&targetFailure.Camera.worldToCameraMatrix.Marker==41,"An early target exception still attempts pose, viewport and both matrices");
        var post=new Borrow();post.Child.AfterLocalWrite=()=>post.Parent.Local.x+=1;
        check(Dispose(post)!=null&&post.Child.LocalWrites==1&&post.Child.WorldWrites==1,"Mid-restore parent change refuses completion without second correction");OtherFields(check,post);
        var render=new Borrow();bool submitted=false,threw=false;
        try {using(render.Scope){render.Camera.RenderAction=()=>{throw new InvalidOperationException("original Render");};render.Camera.Render();}submitted=true;}catch(InvalidOperationException){threw=true;}
        check(threw&&!submitted&&render.Child.Local.z==3,"Render exception restores canonical pose and cannot reach submission continuation");OtherFields(check,render);
        var conflict=new Borrow();conflict.Child.Local.x+=1;submitted=false;
        try {using(conflict.Scope){}submitted=true;}catch(InvalidOperationException){}
        check(!submitted,"A guarded restoration conflict blocks the caller's post-scope submission path");
        var invalid=new NativeTransform();invalid.localScale=new Vector3(float.NaN,1,1);bool admission=false;
        try {new CameraState(new Camera {transform=invalid},null,CameraTransformRestoration.GuardedLocal);}catch(InvalidOperationException){admission=true;}
        check(admission&&invalid.WorldWrites==0&&invalid.LocalWrites==0,"Nonfinite saved context refuses admission before eye borrowing or any pose setter");
        var snapshotCamera=new Camera {transform=new NativeTransform()};snapshotCamera.projectionMatrix=new Matrix4x4 {Marker=31};snapshotCamera.worldToCameraMatrix=new Matrix4x4 {Marker=41};
        snapshotCamera.ResetViewAction=()=>{snapshotCamera.worldToCameraMatrix=new Matrix4x4 {Marker=99};throw new InvalidOperationException("snapshot query");};
        snapshotCamera.ProjectionSetter=value=>{if(value.Marker==31)throw new InvalidOperationException("restore projection");};
        bool snapshotFailed=false;try {new CameraState(snapshotCamera,null,CameraTransformRestoration.GuardedLocal);}catch(InvalidOperationException){snapshotFailed=true;}
        check(snapshotFailed&&snapshotCamera.worldToCameraMatrix.Marker==41,"Constructor snapshot/restore exceptions still restore the independent saved view before refusing admission");
        Diagnostics(check);
    }
    static void Diagnostics(Action<bool,string> check)
    {
        string root=Path.Combine(Path.GetTempPath(),"ugevr-guarded-camera-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var child=new NativeTransform();child.parent=new NativeTransform();var camera=new Camera {transform=child};
            string request=Path.Combine(root,"capture-request");File.WriteAllText(request,"");
            var record=new CameraRestorationPoseDiagnostics(root).Begin(true,request,camera,1);
            using(var scope=new CameraState(camera,record,CameraTransformRestoration.GuardedLocal))
            {child.position=new Vector3(9,8,7);scope.RecordOwnedEyePose();record.Observe("after_left_render");record.Observe("after_right_render");}
            record.ExistingGameCameraRestored=CameraRestorationComparison.Evaluate(camera,new Vector3(1,2,3),new Quaternion(0,0,0,1),record);
            string yaml=record.ToPrivateYaml();
            check(yaml.Contains("selected_restoration_mode: guarded-local")&&yaml.Contains("guarded_local_restoration:")&&!yaml.Contains("local_restoration_experiment:"),"Guarded capture reports its actual selection without pretending to use legacy fallback experiment");
            check(yaml.Contains("applied_space: local")&&yaml.Contains("restoration_returned: true")&&yaml.Contains("post_context: unchanged")&&yaml.Contains("existing_game_camera_restored: true"),"Guarded capture retains actual post-context, completion and unchanged aggregate predicate results");
            check(Encoding.UTF8.GetByteCount(yaml)<=CameraRestorationPoseDiagnostics.MaximumBytes,"Guarded diagnostics retain the existing complete-record byte cap");
        }
        finally
        {
            string resolved=Path.GetFullPath(root),parent=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            if(Path.GetDirectoryName(resolved)!=parent)throw new Exception("Unsafe guarded fixture cleanup.");
            Directory.Delete(resolved,true);
        }
    }
}
