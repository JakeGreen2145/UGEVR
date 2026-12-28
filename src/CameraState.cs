using System;
using UnityEngine;

namespace Ugevr
{
    // Each sequential eye pair borrows one camera. Restore even if Render throws.
    public sealed class CameraState : IDisposable
    {
        Camera camera;
        CameraRestorationPoseRecord diagnostic;
        Vector3 position;
        Quaternion rotation;
        RenderTexture target;
        Matrix4x4 projection, view;
        bool automaticProjection, automaticView;
        Matrix4x4 savedCulling,eyeCulling;
        bool inspectCulling;
        Camera.CameraCallback observeCullingCallback;
        bool borrowedCulling,automaticCulling,ambiguousCulling,watchingCulling,cullingChanged;
        int eyeCallbacks;
        Rect rect;
        bool occlusion;
        int cullingMask;
        Color background;
        CameraClearFlags clearFlags;
        bool restored;
        bool followsParent;
        // This pass only borrows camera settings. The child follows its
        // parent's transform, so writing back a world pose could move it.
        internal static CameraState ForViewmodel(Camera child)
        {
            return new CameraState(child,null,CameraTransformRestoration.World,null,true) { followsParent=true };
        }
        CameraLocalRestoration localRestoration,pooledLocalRestoration;
        bool guardedLocal;
        GuardedCameraFailureRecord failureEvidence;
        internal CameraLocalRestoration CachedLocalRestoration {get {return localRestoration;}}
        internal CameraState() { restored=true; }
        public CameraState(Camera camera) : this(camera,null) {}
        public CameraState(Camera camera,CameraRestorationPoseRecord diagnostic) : this(camera,diagnostic,CameraTransformRestoration.World) {}
        public CameraState(Camera camera,CameraRestorationPoseRecord diagnostic,CameraTransformRestoration mode)
            : this(camera,diagnostic,mode,null) {}
        public CameraState(Camera camera,CameraRestorationPoseRecord diagnostic,CameraTransformRestoration mode,GuardedCameraFailureRecord failureEvidence)
            : this(camera,diagnostic,mode,failureEvidence,false) {}
        public CameraState(Camera camera,CameraRestorationPoseRecord diagnostic,CameraTransformRestoration mode,GuardedCameraFailureRecord failureEvidence,bool inspectCulling)
        {
            restored=true;
            Initialize(camera,diagnostic,mode,failureEvidence,inspectCulling,false);
        }
        internal CameraState Begin(Camera camera,CameraRestorationPoseRecord diagnostic,CameraTransformRestoration mode,GuardedCameraFailureRecord failureEvidence,bool inspectCulling)
        {
            if(!restored) throw new InvalidOperationException("CameraState is already active.");
            Initialize(camera,diagnostic,mode,failureEvidence,inspectCulling,false);
            return this;
        }
        internal CameraState BeginForViewmodel(Camera child)
        {
            if(!restored) throw new InvalidOperationException("CameraState is already active.");
            Initialize(child,null,CameraTransformRestoration.World,null,true,true);
            return this;
        }
        void Initialize(Camera camera,CameraRestorationPoseRecord diagnostic,CameraTransformRestoration mode,GuardedCameraFailureRecord failureEvidence,bool inspectCulling,bool followsParent)
        {
            automaticProjection=false; automaticView=false;
            borrowedCulling=false; automaticCulling=false; ambiguousCulling=false;
            watchingCulling=false; cullingChanged=false; eyeCallbacks=0;
            this.followsParent=followsParent;
            localRestoration=null;
            try
            {
                this.camera=camera;
                this.inspectCulling=inspectCulling;
                if(inspectCulling) savedCulling=camera.cullingMatrix;
                this.diagnostic=diagnostic;
                this.failureEvidence=failureEvidence;
                guardedLocal=mode==CameraTransformRestoration.GuardedLocal;
                if(mode!=CameraTransformRestoration.World && diagnostic!=null)diagnostic.SelectLocalMode(guardedLocal?"guarded-local":"local-with-world-fallback");
                var camTransform=camera.transform;
                position=camTransform.position; rotation=camTransform.rotation;
                if(mode!=CameraTransformRestoration.World)
                {
                    if(pooledLocalRestoration==null) pooledLocalRestoration=new CameraLocalRestoration();
                    pooledLocalRestoration.Reset(camera,position,rotation,guardedLocal);
                    localRestoration=pooledLocalRestoration;
                    if(diagnostic!=null)diagnostic.SelectLocalRestoration(localRestoration);
                    if(guardedLocal && localRestoration.AdmissionRefusal!=null)
                    {
                        NoteFailure(localRestoration.AdmissionRefusal,"constructor_admission");
                        throw new InvalidOperationException("Guarded camera restoration admission refused: "+localRestoration.AdmissionRefusal);
                    }
                }
                else if(pooledLocalRestoration!=null)
                {
                    pooledLocalRestoration.ReleaseEngineReferences();
                }
                if(diagnostic!=null)diagnostic.ObserveSavedWorld(position,rotation);
                target=camera.targetTexture; projection=camera.projectionMatrix;
                view=camera.worldToCameraMatrix; rect=camera.rect;
                occlusion=camera.useOcclusionCulling; background=camera.backgroundColor;
                cullingMask=camera.cullingMask;
                clearFlags=camera.clearFlags;
                // Unity exposes matrix values, not whether a setter override is active.
                // Compare against the engine's own defaults rather than approximating
                // aspect/physical-camera/parent conventions. No rendering occurs here.
                Exception snapshotFailure=null;
                try
                {
                    camera.ResetProjectionMatrix();
                    automaticProjection=UnityValue.ExactFiniteMatrixEqual(projection,camera.projectionMatrix);
                    camera.ResetWorldToCameraMatrix();
                    automaticView=UnityValue.ExactFiniteMatrixEqual(view,camera.worldToCameraMatrix);
                }
                catch(Exception error) {if(!guardedLocal)throw;snapshotFailure=error;}
                finally
                {
                    if(guardedLocal)
                    {
                        if(!automaticProjection)
                        {
                            try { camera.projectionMatrix=projection; }
                            catch(Exception error) { if(snapshotFailure==null) snapshotFailure=error; }
                        }
                        if(!automaticView)
                        {
                            try { camera.worldToCameraMatrix=view; }
                            catch(Exception error) { if(snapshotFailure==null) snapshotFailure=error; }
                        }
                    }
                    else
                    {
                        if (!automaticProjection) camera.projectionMatrix=projection;
                        if (!automaticView) camera.worldToCameraMatrix=view;
                    }
                }
                if(snapshotFailure!=null) {NoteFailure("matrix_snapshot_or_restore_exception","constructor_matrix_admission");throw new InvalidOperationException("Guarded camera restoration admission failed: matrix_snapshot_or_restore_exception",snapshotFailure);}
                restored=false;
            }
            catch
            {
                restored=true;
                this.camera=null;
                this.diagnostic=null;
                this.failureEvidence=null;
                this.target=null;
                if(pooledLocalRestoration!=null) pooledLocalRestoration.ReleaseEngineReferences();
                throw;
            }
        }
        void NoteFailure(string reason,string phase="guarded_dispose")
        {if(failureEvidence!=null)try {failureEvidence.Failed(localRestoration,reason,phase);}catch {}}
        public void RecordOwnedEyePose() {if(localRestoration!=null)localRestoration.RecordOwnedEyePose();}
        // Compare desktop and first-eye values before resetting. An override
        // that matches the eye default needs a second comparison on disposal.
        public void PrepareEyeCulling() { PrepareEyeCulling(true); }
        internal void PrepareEyeCulling(bool watchBuiltIn)
        {
            if(restored) throw new ObjectDisposedException("CameraState");
            if(!inspectCulling) throw new InvalidOperationException("Eye culling was not selected before borrowing the camera.");
            if(!borrowedCulling)
            {
                automaticCulling=!UnityValue.ExactFiniteMatrixEqual(savedCulling,camera.cullingMatrix);
                borrowedCulling=true;
                camera.ResetCullingMatrix();
                eyeCulling=camera.cullingMatrix;
                ambiguousCulling=!automaticCulling && UnityValue.ExactFiniteMatrixEqual(savedCulling,eyeCulling);
            }
            else
            {
                camera.ResetCullingMatrix();
                eyeCulling=camera.cullingMatrix;
            }
            eyeCallbacks=0;
            cullingChanged=false;
            if(watchBuiltIn && !watchingCulling)
            {
                if(observeCullingCallback==null) observeCullingCallback=ObserveCulling;
                Camera.onPreRender+=observeCullingCallback;
                watchingCulling=true;
            }
        }
        internal void ObserveCulling(Camera rendering)
        {
            if(rendering!=camera || rendering==null) return;
            ++eyeCallbacks;
            // Never throw through a game callback. Reject after Render returns.
            try { cullingChanged|=!UnityValue.ExactFiniteMatrixEqual(eyeCulling,rendering.cullingMatrix); }
            catch(Exception) { cullingChanged=true; }
        }
        public void VerifyEyeCulling()
        {
            StopWatchingCulling();
            if(eyeCallbacks!=1)
                throw new InvalidOperationException("Expected one scene camera pre-render callback for eye culling, observed "+eyeCallbacks+".");
            if(cullingChanged || !UnityValue.ExactFiniteMatrixEqual(eyeCulling,camera.cullingMatrix))
                throw new InvalidOperationException("Eye culling matrix changed during render. Check game camera overrides before retrying.");
        }
        void StopWatchingCulling()
        {
            if(!watchingCulling) return;
            Camera.onPreRender-=observeCullingCallback;
            watchingCulling=false;
        }
        void RestoreCulling()
        {
            if(automaticCulling || ambiguousCulling)
            {
                camera.ResetCullingMatrix();
                if(automaticCulling || UnityValue.ExactFiniteMatrixEqual(savedCulling,camera.cullingMatrix)) return;
            }
            camera.cullingMatrix=savedCulling;
        }
        public void Dispose()
        {
            if (restored) return;
            StopWatchingCulling();
            restored=true;
            try
            {
                if(camera==null)
                {
                    if(guardedLocal) {NoteFailure("camera_unavailable");throw new InvalidOperationException("Guarded camera restoration failed: camera_unavailable");}
                    return;
                }
                if(guardedLocal) {DisposeGuarded();return;}
                try { DisposeStandard(); }
                finally { if(borrowedCulling) RestoreCulling(); }
            }
            finally
            {
                camera=null;
                diagnostic=null;
                failureEvidence=null;
                target=null;
                if(pooledLocalRestoration!=null) pooledLocalRestoration.ReleaseEngineReferences();
            }
        }
        void DisposeStandard()
        {
            bool useLocal=false;
            if(localRestoration!=null)
            {
                useLocal=localRestoration.ChooseLocal();
                if(diagnostic!=null)diagnostic.Observe("before_camera_state_dispose");
            }
            try
            {
                camera.targetTexture=target;
                if(useLocal)localRestoration.RestoreLocal();
                else if(!followsParent) {camera.transform.position=position; camera.transform.rotation=rotation;}
                camera.rect=rect; camera.useOcclusionCulling=occlusion;
                camera.cullingMask=cullingMask;
                camera.backgroundColor=background; camera.clearFlags=clearFlags;
                if (automaticProjection) camera.ResetProjectionMatrix(); else camera.projectionMatrix=projection;
                if (automaticView) camera.ResetWorldToCameraMatrix(); else camera.worldToCameraMatrix=view;
                if(localRestoration!=null) {localRestoration.ObserveAfterRestoration();localRestoration.Completed();}
                if(diagnostic!=null)diagnostic.Observe("after_camera_state_dispose");
            }
            catch {if(localRestoration!=null)localRestoration.Failed();throw;}
        }
        void DisposeGuarded()
        {
            Exception first=null;string conflict=null;bool local=false;
            try {local=localRestoration.ChooseLocal();if(!local)conflict=localRestoration.Refusal;}
            catch(Exception error){first=error;conflict="eligibility_query_failed";}
            if(diagnostic!=null)diagnostic.Observe("before_camera_state_dispose");
            // Eligibility refusal never writes either local or world pose. Other
            // borrowed fields each get one independent restoration attempt.
            try {camera.targetTexture=target;} catch(Exception error){if(first==null)first=error;}
            if(local && !localRestoration.AlreadyRestoredNoWrite)
            {
                try {localRestoration.RestoreLocal();} catch(Exception error){if(first==null)first=error;}
            }
            try {camera.rect=rect;} catch(Exception error){if(first==null)first=error;}
            try {camera.useOcclusionCulling=occlusion;} catch(Exception error){if(first==null)first=error;}
            try {camera.cullingMask=cullingMask;} catch(Exception error){if(first==null)first=error;}
            try {camera.backgroundColor=background;} catch(Exception error){if(first==null)first=error;}
            try {camera.clearFlags=clearFlags;} catch(Exception error){if(first==null)first=error;}
            try {if(automaticProjection)camera.ResetProjectionMatrix();else camera.projectionMatrix=projection;} catch(Exception error){if(first==null)first=error;}
            try {if(automaticView)camera.ResetWorldToCameraMatrix();else camera.worldToCameraMatrix=view;} catch(Exception error){if(first==null)first=error;}
            if(borrowedCulling)
            {
                try {RestoreCulling();} catch(Exception error){if(first==null)first=error;}
            }
            try {localRestoration.ObserveAfterRestoration();} catch(Exception error){if(first==null)first=error;}
            if(local && first==null)conflict=localRestoration.GuardedResultRefusal();
            if(first==null && conflict==null)localRestoration.Completed();else localRestoration.GuardedFailed(conflict);
            if(diagnostic!=null)diagnostic.Observe("after_camera_state_dispose");
            // Dispose runs before SetEyeTextures/Submit in the injector. Refusal
            // or partial cleanup therefore prevents this pair from submission.
            if(first!=null || conflict!=null)
            {
                NoteFailure(conflict??"restoration_setter_or_query_exception");
                throw new InvalidOperationException("Guarded camera restoration failed: "+(conflict??"restoration_setter_or_query_exception"),first);
            }
        }
    }
}
