using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Ugevr;
using UnityEngine;

public partial class Injector
{
    // All admission and request ownership is per pair. A file appearing
    // during Camera.Render cannot retroactively change the submission mode.
    struct PairCapture
    {
        internal long Started;
        internal string RequestPath;
        internal bool PoseRequested;
        internal CameraRestorationPoseDiagnostics Diagnostics;
        internal CameraPoseCaptureRequest Request;
        internal CameraRestorationPoseRecord Pose;
        internal GuardedCameraFailureRecord Failure;
        internal bool Enabled;
        internal string[] Hierarchy;
        internal CaptureRequestAdmission Admission;
        internal int CopiedEyes;
    }

    void AdmitCapture(ref PairCapture capture, Camera camera, bool captureHud, Vector3 basePosition, Quaternion baseRotation)
    {
        capture.Started = Stopwatch.GetTimestamp();
        if (cameraTransformRestoration == CameraTransformRestoration.GuardedLocal)
            capture.Failure = guardedFailureDiagnostics?.Begin(frameId, generation, rendered + 1);
        var poseRequests = cameraPoseCaptureRequests;
        var poseDiagnostics = capture.Diagnostics = cameraPoseDiagnostics;
        capture.RequestPath = captureRequestPath;
        capture.PoseRequested = poseRequests != null;
        string captureError;
        bool captureReady=captureWriter.Ready(out captureError) && capturesEnabled;
        if (!captureHud && overlaySettings.CaptureOverlayCanvases && (captureNativeUiState || overlaySettings.CaptureBeforeUi))
            captureReady=false;
        if(captureError!=null) Logger.LogWarning("CAPTURE_WRITE_FAILED "+captureError);
        var poseRequest=capture.Request=poseRequests==null?null:poseRequests.BeforePair(captureReady,poseDiagnostics.Attempts<CameraRestorationPoseDiagnostics.MaximumCaptures);
        string admittedRequest=poseRequest==null?capture.RequestPath:poseRequest.RequestPath;
        bool pairCaptureEnabled=captureReady && (poseRequests==null || poseRequest!=null);
        // Freeze capture admission before choosing the submit event. Late files
        // stay on disk until a pair that retains its textures for event 2.
        if((steadyStatePose || refineEyeView || captureEyeHierarchy) && pairCaptureEnabled) pairCaptureEnabled=File.Exists(admittedRequest);
        capture.Enabled = pairCaptureEnabled;
        capture.Hierarchy=captureEyeHierarchy && pairCaptureEnabled?new string[2]:null;
        capture.Admission=CaptureRequestAdmission.BeforePair(captureNativeUiState,pairCaptureEnabled,captureHud,admittedRequest,overlaySettings.CaptureBeforeUi);
        capture.Pose=poseRequest==null?null:poseDiagnostics.Begin(true,admittedRequest,camera,frameId,basePosition,baseRotation,generation,rendered+1);
        if(poseRequests!=null && poseRequests.LastError!=cameraPoseAdmissionError)
        {
            cameraPoseAdmissionError=poseRequests.LastError;
            if(!String.IsNullOrEmpty(cameraPoseAdmissionError)) Logger.LogWarning("CAMERA_POSE_CAPTURE_ADMISSION "+cameraPoseAdmissionError+"; request retained, image capture deferred.");
        }
    }

    bool ConsumeCapture(ref PairCapture capture)
    {
        // A producer may still hold capture-request open. A diagnostic file
        // conflict must not tear down an already submitted stereo session.
        try
        {
            return !capture.PoseRequested ? capture.Admission.TryConsume(capture.RequestPath) :
                capture.Request != null && capture.Request.TryConsume(capture.Admission, capture.Pose != null);
        }
        catch(Exception error) when (error is IOException || error is UnauthorizedAccessException)
        {
            if(!captureDeleteWarning) Logger.LogWarning("CAPTURE_REQUEST_DEFERRED "+error.GetType().Name);
            captureDeleteWarning=true;
            return false;
        }
    }

    void CaptureSubmittedPair(ref PairCapture capture, Camera camera, Vector3 basePosition, Quaternion baseRotation,
        RigidPose head, RigidPose rawAnchor, RigidPose anchor, EyeView eyeView, OverlayCanvasScope overlays)
    {
        if (!ConsumeCapture(ref capture)) return;
        var cameraPoseDetails = capture.Pose;
        long readStartTicks=Stopwatch.GetTimestamp();
        var snapshots=new System.Collections.Generic.List<EyeSnapshot>(7);
        Texture2D staging=null;
        captureDeleteWarning=false;
        if(cameraPoseDetails!=null)cameraPoseDetails.CaptureRequestConsumed=true;
        try
        {
            if(cameraPoseDetails!=null)cameraPoseDetails.EyeCaptureAttempts=1;
            snapshots.Add(CaptureEye(ref staging,eyes[0],"eye-0"));
            if(cameraPoseDetails!=null)cameraPoseDetails.EyeCaptureAttempts=2;
            snapshots.Add(CaptureEye(ref staging,eyes[1],"eye-1"));
            if(cameraPoseDetails!=null)cameraPoseDetails.EyeCapturesReturned=true;
            if(capture.CopiedEyes==2)
            {
                snapshots.Add(CaptureEye(ref staging,beforeUiEyes[0],"before-ui-0"));
                snapshots.Add(CaptureEye(ref staging,beforeUiEyes[1],"before-ui-1"));
                if(overlaySettings.CaptureUncroppedUi)
                {
                    snapshots.Add(CaptureEye(ref staging,uncroppedUiEyes[0],"uncropped-ui-0"));
                    snapshots.Add(CaptureEye(ref staging,uncroppedUiEyes[1],"uncropped-ui-1"));
                }
                if(captureOpaqueLeft) snapshots.Add(CaptureEye(ref staging,opaqueLeft,"opaque-0"));
            }
            else if(capture.Admission.CaptureBeforeUi)
                Logger.LogWarning("CAPTURE_BEFORE_UI no separate UI pair at frame="+rendered);
        }
        finally
        {
            if(staging!=null) Destroy(staging);
            if(cameraPoseDetails!=null)cameraPoseDetails.Observe("after_eye_captures");
        }
        long readEndTicks=Stopwatch.GetTimestamp();
        bool gameCameraRestored=cameraPoseDetails==null?
            camera.transform.position==basePosition && camera.transform.rotation==baseRotation:
            CameraRestorationComparison.Evaluate(camera,basePosition,baseRotation,cameraPoseDetails);
        if(cameraPoseDetails!=null)cameraPoseDetails.ExistingGameCameraRestored=gameCameraRestored;
        if(eyeBodyFilter!=null) Logger.LogInfo("EYE_BODY_FILTER frame="+rendered+" status="+eyeBodyFilter.Status);
        string receipt=CaptureJson(head,rawAnchor,anchor,pairActualEyes,gameCameraRestored,eyeView,capture.Hierarchy,capture.CopiedEyes==2 && overlaySettings.CaptureUncroppedUi);
        try { CameraDiagnostics.Write(evidenceDir,rendered,system,camera,pairBeforeRenderProjection,overlays==null?null:overlays.DiagnosticJson(),captureNearbyRenderers?(float)unitsPerMeter:0); }
        catch (Exception diagnosticError) { Logger.LogWarning("Capture diagnostics unavailable: "+diagnosticError.Message); }
        long diagnosticEndTicks=Stopwatch.GetTimestamp();
        ulong ticket=bitmapDir==null ? 0 : BeginDeferredMirrorCapture(Path.Combine(bitmapDir,"compositor-left-"+rendered+".bmp"),
            Path.Combine(bitmapDir,"compositor-right-"+rendered+".bmp"),generation,frameId);
        if(bitmapDir==null)
            captureWriter.Start(evidenceDir,rendered.ToString(CultureInfo.InvariantCulture),snapshots.ToArray(),receipt);
        else if(ticket==0) Logger.LogWarning("CAPTURE_WRITE_FAILED mirror capture already pending");
        else
        {
            schedule.QueueMirror();
            GL.IssuePluginEvent(renderEvent,2);
            captureWriter.Start(evidenceDir,rendered.ToString(CultureInfo.InvariantCulture),snapshots.ToArray(),receipt,ticket);
        }
        double ms=1000.0/Stopwatch.Frequency;
        Logger.LogInfo("CAPTURE_TIMING frame="+rendered+" images="+snapshots.Count+
            " pairToReadMs="+Number((readStartTicks-capture.Started)*ms)+
            " readbackMs="+Number((readEndTicks-readStartTicks)*ms)+
            " diagnosticsMs="+Number((diagnosticEndTicks-readEndTicks)*ms)+
            " enqueueMs="+Number((Stopwatch.GetTimestamp()-diagnosticEndTicks)*ms));
    }

    void FinishCapture(ref PairCapture capture)
    {
        try
        {
            if (capture.Failure != null)
            {
                capture.Failure.PublishAfterPairUnwind();
                if (!String.IsNullOrEmpty(guardedFailureDiagnostics.LastError))
                    Logger.LogWarning("GUARDED_CAMERA_FAILURE_EVIDENCE " + guardedFailureDiagnostics.LastError +
                        " stage=" + guardedFailureDiagnostics.LastFailureStage + " exception_kind=" + guardedFailureDiagnostics.LastExceptionKind);
            }
            if (capture.Pose != null)
            {
                capture.Pose.Publish();
                Logger.LogInfo("CAMERA_RESTORATION_POSE_DIAGNOSTIC attempts=" + capture.Diagnostics.Attempts + " error=" + capture.Diagnostics.LastError);
            }
        }
        finally { capture.Request?.Dispose(); }
    }

    EyeSnapshot CaptureEye(ref Texture2D image,RenderTexture source,string prefix)
    {
        var old=RenderTexture.active;
        try
        {
            RenderTexture.active=source;
            // All targets in a pair use the eye size. The byte[] overload of
            // GetRawTextureData copies the pixels before the next ReadPixels.
            if(image==null) image=new Texture2D(source.width,source.height,TextureFormat.RGB24,false);
            else if(image.width!=source.width || image.height!=source.height)
                throw new InvalidOperationException("Capture targets must match the eye size.");
            image.ReadPixels(new Rect(0,0,image.width,image.height),0,0,false);
            return new EyeSnapshot(prefix,image.width,image.height,image.GetRawTextureData());
        }
        finally { RenderTexture.active=old; }
    }
    static string VectorJson(Position p) { return "["+Number(p.X)+","+Number(p.Y)+","+Number(p.Z)+"]"; }
    static string QuaternionJson(Orientation q) { return "["+Number(q.X)+","+Number(q.Y)+","+Number(q.Z)+","+Number(q.W)+"]"; }
    static string PanelJson(PanelCoverage coverage)
    {
        if(coverage.Oblique)
        {
            var c=coverage.Corners;
            return "{\"runs\":"+coverage.Runs.Count+",\"corners\":["+VectorJson(c[0])+","+VectorJson(c[1])+","+
                VectorJson(c[2])+","+VectorJson(c[3])+"]}";
        }
        var p=coverage.Runs[0];
        return "["+p.Left+","+p.Bottom+","+p.Width+","+p.Height+"]";
    }
    string CaptureJson(RigidPose head,RigidPose rawAnchor,RigidPose anchor,RigidPose[] eye,bool restored,EyeView eyeView,string[] hierarchy,bool hasUncroppedUi)
    {
        return "{\"evidenceVersion\":2,\"frame\":"+rendered+",\"vrFrameId\":"+frameId+",\"generation\":"+generation+
            ",\"correlation\":"+session.CaptureCorrelationJson()+
            (outerTaa==null?"":outerTaa.CaptureJson())+
            ",\"gameFrame\":"+Time.frameCount+",\"unitsPerMeter\":"+Number(unitsPerMeter)+
            ",\"poseCompletionWaitMs\":"+poseCompletionWaitMs+",\"poseWaitAttempts\":"+schedule.WaitAttempts+
            ",\"poseWaitHits\":"+schedule.WaitHits+",\"poseWaitTotalMs\":"+Number(schedule.WaitTotalMs)+
            ",\"earlyPose\":"+earlyPose.ToString().ToLowerInvariant()+",\"poseRequestFrame\":"+schedule.PoseFrame+
            ",\"renderScale\":\""+session.EyeTarget.Scale+"\",\"eyeWidth\":"+eyes[0].width+",\"eyeHeight\":"+eyes[0].height+
            (hasUncroppedUi?((copiedPanels[0].Oblique || copiedPanels[1].Oblique)?
                ",\"panelCopyRegionsBottomLeft\":[":",\"panelCopyXYWHBottomLeft\":[")+PanelJson(copiedPanels[0])+","+PanelJson(copiedPanels[1])+"]":"")+
            ",\"copyPanelOnly\":"+overlaySettings.CopyPanelOnly.ToString().ToLowerInvariant()+
            ",\"matchEyeFov\":"+overlaySettings.MatchEyeFov.ToString().ToLowerInvariant()+
            ",\"retainGameTilt\":"+retainGameTilt.ToString().ToLowerInvariant()+
            ",\"originPosition\":"+VectorJson(origin.Center)+",\"originRotation\":"+QuaternionJson(origin.Rotation)+
            ",\"originYaw\":"+QuaternionJson(origin.Yaw)+",\"originHorizon\":"+QuaternionJson(origin.Horizon)+
            ",\"cameraOffsetMm\":["+origin.Offset.Millimeters+"],\"cameraSlot\":\""+origin.Offset.Slot+"\""+
            ",\"headPosition\":"+VectorJson(head.Position)+",\"headRotation\":"+QuaternionJson(head.Rotation)+
            (baseMotion==null?"":",\"rawBasePosition\":"+VectorJson(rawAnchor.Position)+",\"rawBaseRotation\":"+QuaternionJson(rawAnchor.Rotation))+
            ",\"basePosition\":"+VectorJson(anchor.Position)+",\"baseRotation\":"+QuaternionJson(anchor.Rotation)+
            ",\"eye0Position\":"+VectorJson(eye[0].Position)+",\"eye1Position\":"+VectorJson(eye[1].Position)+
            ",\"eye0Rotation\":"+QuaternionJson(eye[0].Rotation)+",\"eye1Rotation\":"+QuaternionJson(eye[1].Rotation)+
            (eyeView==null?"":eyeView.Json())+
            (hierarchy==null?"":",\"eyeHierarchy\":["+hierarchy[0]+","+hierarchy[1]+"]")+
            ",\"gameCameraRestored\":"+restored.ToString().ToLowerInvariant()+"}";
    }
}
