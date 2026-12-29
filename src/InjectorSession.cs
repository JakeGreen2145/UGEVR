using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace Ugevr
{
    public sealed class SessionCommand
    {
        public long Revision;
        public bool Enabled;
        public string Recenter;
        public CameraOffset Camera;
        public float? Units;
        public bool? Tilt;
        public ControlledPanelPlacement? PanelPlacement;
        public string Extension, ExtensionApproval;
        internal string RenderScale;
        internal Dictionary<string,string> Components;
        public bool ChangesTracking { get { return Units.HasValue || Tilt.HasValue; } }
        public bool NeedsPose { get { return Recenter!=null || Camera!=null || ChangesTracking; } }
    }

    // Flat protocol only. No YAML library, dynamic code, file inclusion or object binding.
    public sealed class InjectorSession
    {
        static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        internal EngineCallbacks Callbacks { get; set; }
        readonly string directory;
        readonly string commandPath, quickActionPath;
        string quickAction;
        internal string TakeQuickAction() { return Interlocked.Exchange(ref quickAction, null); }
        readonly string statusPath;
        readonly string runId;
        internal string RunId { get { return runId; } }
        internal string AgentDirectory { get; private set; }
        readonly string processIdText;
        readonly int processId;
        byte[] commandBuffer;
        string lastIgnoredCommand;
        long lastIgnoredRevision;
        DateTime nextPoll = DateTime.MinValue, nextStatus = DateTime.MinValue;
        public long AcknowledgedRevision;
        long cancelledRevision;
        internal bool OpenXrFrame { get; set; }
        public EyeTargetSize EyeTarget;
        internal string StartupRenderScale { get; set; }
        internal Action ReadLiveComponents { get; set; }
        internal readonly Dictionary<string,string> LiveSettings = new Dictionary<string,string>();
        internal readonly Dictionary<string,string> StartupSettings = new Dictionary<string,string>();
        long scaleRevision, componentRevision;
        string reloadError;
        public string SpectatorMode { get; private set; }
        public string DesktopSuppressionOverride { get; private set; }
        public ControlledPanelPlacement AppliedPanelPlacement { get; private set; }

        internal void ApplyPanelPlacement(ControlledPanelPlacement placement)
        {
            PanelPlacementSettings.FormatDefault(placement);
            AppliedPanelPlacement = placement;
        }
        internal string StartupValue(string key)
        {
            return Available ? RuntimeSettings.Read(key, startupRead) : null;
        }
        public void ApplyStartupSpectator()
        {
            string selected = StartupValue(SpectatorSettings.EnvironmentKey);
            if (selected != null) SpectatorMode = SpectatorSettings.Validate(selected);
        }
        public bool? ApplyStartupDesktopSuppression()
        {
            ApplyStartupSpectator();
            string value = StartupValue(SpectatorSettings.SuppressionEnvironmentKey);
            if (value != null)
            {
                DesktopSuppressionOverride = SpectatorSettings.ValidateSuppression(value);
                return DesktopSuppressionOverride == "true";
            }
            // Existing profiles use an explicit spectator "off" for normal desktop interaction.
            return SpectatorMode == "off" ? (bool?)false : null;
        }
        public int? PoseCompletionWaitMs { get; private set; }
        public int ApplyStartupPoseWait(int fallback)
        {
            var selected = StartupValue(PoseCompletionBudget.EnvironmentKey);
            var value = PoseCompletionBudget.Validate(selected ?? fallback.ToString(CultureInfo.InvariantCulture));
            int ms = int.Parse(value, CultureInfo.InvariantCulture);
            PoseCompletionWaitMs = ms;
            return ms;
        }
        public string EyeNearClipLimitMeters;
        public string AppliedGamePreset = "";
        public string AppliedRenderPreset = "";
        public ulong? CameraShortcutCount;
        public string GameplayInputState;
        readonly CameraOffset startupCamera = CameraOffset.Default;
        public CameraOffset AppliedCamera = CameraOffset.Default;
        string trackingStatus = "";
        public int[] BaseMotion { get; private set; }
        string liveTrackingStatus = "";
        string extensionStatus;
        public bool AttachmentHost { get; set; }
        public bool AttachmentLoaded { get; set; }
        public bool LuaHost { get; set; }
        string calibrationStatus;
        long calibrationRevision;
        string calibrationOperation = "none";
        internal void EnableCalibrationReporting() { calibrationStatus="calibration_state: uncalibrated\n"; }
        internal void RecordCalibration(string source, string horizontal, string height, string yaw, string horizon,
            SessionCommand command)
        {
            if (command!=null)
            {
                calibrationRevision=command.Revision;
                calibrationOperation=command.Recenter;
            }
            calibrationStatus="calibration_state: calibrated\ncalibration_source: "+Scalar(source)+
                "\ncalibration_revision: "+calibrationRevision.ToString(CultureInfo.InvariantCulture)+
                "\ncalibration_operation: "+Scalar(calibrationOperation)+
                "\ncalibration_horizontal_m: "+Scalar(horizontal)+"\ncalibration_height_m: "+Scalar(height)+
                "\ncalibration_yaw_deg: "+Scalar(yaw)+"\ncalibration_horizon_xyzw: "+Scalar(horizon)+"\n";
        }
        public void ApplyTracking(SessionCommand command, ref double units, ref bool tilt)
        {
            if (!command.ChangesTracking) return;
            if (command.Units.HasValue) units=command.Units.Value;
            if (command.Tilt.HasValue) tilt=command.Tilt.Value;
            RecordLiveTracking(command.Revision,units,tilt);
        }

        internal void ApplyQuickTracking(float? scale, bool? retainTilt, ref double units, ref bool tilt)
        {
            if (scale.HasValue) units=scale.Value;
            if (retainTilt.HasValue) tilt=retainTilt.Value;
            if (trackingStatus.Length!=0) RecordLiveTracking(AcknowledgedRevision,units,tilt);
        }

        void RecordLiveTracking(long revision, double units, bool tilt)
        {
            liveTrackingStatus="tracking_revision: "+revision.ToString(CultureInfo.InvariantCulture)+
                "\nlive_Tracking_UnitsPerMeter: "+Scalar(((float)units).ToString("R",CultureInfo.InvariantCulture))+
                "\nlive_Tracking_RetainGamePitchAndRoll: "+(tilt?"true":"false")+"\n";
        }

        public bool ApplyStartupTracking(ref double unitsPerMeter, ref bool retainTilt)
        {
            string units = StartupValue("UGEVR_TRACKING_UNITS");
            string tilt = StartupValue("UGEVR_TRACKING_TILT");
            if (units == null && tilt == null) return false;
            float scale;
            if (!Single.TryParse(units, NumberStyles.Float, CultureInfo.InvariantCulture, out scale)
                || Single.IsInfinity(scale) || !(scale > 0) || (tilt != "true" && tilt != "false"))
                throw new ArgumentException("Invalid or incomplete startup tracking profile.");
            string motion = StartupValue(CameraMotionSettings.EnvironmentKey);
            if (motion != null) BaseMotion = CameraMotionSettings.Parse(motion);
            unitsPerMeter = scale;
            retainTilt = tilt == "true";
            trackingStatus = "Tracking_UnitsPerMeter: " + Scalar(scale.ToString("R", CultureInfo.InvariantCulture)) +
                "\nTracking_RetainGamePitchAndRoll: " + tilt + "\n";
            if (motion != null) trackingStatus += "base_motion_ms: " + Scalar(motion) + "\n";
            return true;
        }
        public bool ApplicationQuit;
        public string LastError = "";
        // Terminal setup failure survives warning replacement and command acknowledgments.
        public string InitializationError = "";
        internal Func<string> FeatureSummary { get; set; }
        internal QuickProfileClient QuickProfiles { get; private set; }
        public bool Available { get { return directory != null; } }
        readonly Func<string, string> startupRead;

        public InjectorSession(string runId, string directory, int processId)
            : this(runId, directory, processId, null) { }

        internal InjectorSession(string runId, string directory, int processId, Func<string, string> read)
        {
            startupRead = read;
            Guid parsed;
            if (String.IsNullOrEmpty(runId) && String.IsNullOrEmpty(directory)) return;
            if (!TryGuid(runId, out parsed) || String.IsNullOrEmpty(directory) || !Path.IsPathRooted(directory))
                throw new ArgumentException("A session needs a GUID and an absolute directory.");
            this.runId = parsed.ToString("D");
            this.directory = Path.GetFullPath(directory);
            AgentDirectory = Path.Combine(this.directory, "agent-context");
            quickActionPath = Path.Combine(AgentDirectory, "quick-action.json");
            this.commandPath = Path.Combine(this.directory, "command.txt");
            this.statusPath = Path.Combine(this.directory, "injector-status.yaml");
            this.processId = processId;
            this.processIdText = processId.ToString(CultureInfo.InvariantCulture);
            if (StartupValue("UGEVR_QUICK_PROFILE") == "1") QuickProfiles = new QuickProfileClient(this.directory, this.runId);
            Directory.CreateDirectory(this.directory);
            timeline=new SessionTimeline(this.directory,this.runId,processId);
            string camera = StartupValue(CameraOffset.EnvironmentKey);
            if (camera != null) startupCamera = AppliedCamera = CameraOffset.Parse(camera);
        }

        // The player uses background I/O. Protocol fixtures can still drive a
        // synchronous session with a deterministic clock.
        internal SessionFiles Files;
        internal void UseBackgroundFiles()
        {
            if (Available) Files=new SessionFiles(ReadCommand,WriteStatus);
        }

        string ReadCommand()
        {
            // Use the existing background command poll. Claim before reading so
            // a replacement published concurrently cannot be deleted by us.
            if (quickAction == null && File.Exists(quickActionPath))
            {
                string claim = quickActionPath + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.Move(quickActionPath, claim);
                    byte[] data;
                    using (var reader = new BinaryReader(File.OpenRead(claim)))
                        data = reader.ReadBytes(4097);
                    if (data.Length <= 4096) Interlocked.Exchange(ref quickAction, StrictUtf8.GetString(data));
                }
                catch (Exception) { } // A bad local action must not block controller commands.
                finally { try { File.Delete(claim); } catch (Exception) { } }
            }
            if (!File.Exists(commandPath)) return null;
            byte[] bytes = commandBuffer ?? (commandBuffer = new byte[4097]);
            int count=0;
            using (var input=new FileStream(commandPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete))
            {
                while (count<bytes.Length)
                {
                    int read=input.Read(bytes,count,bytes.Length-count);
                    if (read==0) break;
                    count+=read;
                }
            }
            if (count>4096) throw new FormatException("Command exceeds 4096 bytes.");
            return StrictUtf8.GetString(bytes,0,count);
        }

        public SessionCommand Poll(DateTime now)
        {
            if (!Available) return null;
            try
            {
                string content;
                if (Files!=null)
                {
                    bool due=now>=nextPoll;
                    if (Files.Poll(due,out content)) nextPoll=now.AddMilliseconds(250);
                }
                else
                {
                    if (now<nextPoll) return null;
                    nextPoll=now.AddMilliseconds(250);
                    content=ReadCommand();
                }
                if (content==null) return null;
                if (lastIgnoredCommand!=null && String.Equals(content,lastIgnoredCommand,StringComparison.Ordinal) &&
                    !IsPendingRevision(lastIgnoredRevision)) return null;
                string[] lines=content.Split('\n');
                string id = null, revision = null, enabled = null, recenter = null, camera = null;
                string units=null, tilt=null, panelPlacement=null, extension=null, approval=null;
                string renderScale=null;
                Dictionary<string,string> components=null;
                foreach (string line in lines)
                {
                    if (line.Trim().Length == 0) continue;
                    int equals = line.IndexOf('=');
                    if (equals <= 0) throw new FormatException("Expected key=value.");
                    string key=line.Substring(0,equals).Trim(), value=line.Substring(equals+1).Trim();
                    switch (key)
                    {
                        case "run_id": if (id != null) throw new FormatException("Duplicate run_id."); id=value; break;
                        case "revision": if (revision != null) throw new FormatException("Duplicate revision."); revision=value; break;
                        case "enabled": if (enabled != null) throw new FormatException("Duplicate enabled."); enabled=value; break;
                        case "recenter": if (recenter != null) throw new FormatException("Duplicate recenter."); recenter=value; break;
                        case "camera": if (camera != null) throw new FormatException("Duplicate camera."); camera=value; break;
                        case "units_per_meter": if (units!=null) throw new FormatException("Duplicate units_per_meter."); units=value; break;
                        case "retain_game_tilt": if (tilt!=null) throw new FormatException("Duplicate retain_game_tilt."); tilt=value; break;
                        case "panel_placement": if (panelPlacement!=null) throw new FormatException("Duplicate panel_placement."); panelPlacement=value; break;
                        case "render_scale":
                            if (renderScale!=null) throw new FormatException("Duplicate render_scale.");
                            renderScale=EyeTargetSize.ValidateScale(value);
                            break;
                        case "extension": if (extension!=null) throw new FormatException("Duplicate extension."); extension=value; break;
                        case "extension_approval": if (approval!=null) throw new FormatException("Duplicate extension_approval."); approval=value; break;
                        default:
                            if (!key.StartsWith("component_",StringComparison.Ordinal))
                                throw new FormatException("Unsupported command key: " + key);
                            if (components==null) components=new Dictionary<string,string>();
                            string field=key.Substring(10);
                            components.Add(field,LiveComponents.Validate(field,value));
                            break;
                    }
                }
                Guid parsed;
                if (!TryGuid(id, out parsed) || parsed.ToString("D") != runId) throw new FormatException("Command run_id does not match this run.");
                long number;
                if (!Int64.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number <= 0)
                    throw new FormatException("Revision must be a positive integer.");
                if (!IsPendingRevision(number)) { lastIgnoredCommand=content; lastIgnoredRevision=number; return null; }
                lastIgnoredCommand=null; lastIgnoredRevision=0;
                bool active;
                if (enabled == "true") active=true; else if (enabled == "false") active=false; else throw new FormatException("enabled must be true or false.");
                if (recenter != null && recenter != "true" && recenter != "position" && recenter != "yaw" && recenter != "height" && recenter != "false"
                    && recenter != "horizontal" && recenter != "horizon" && recenter != "rotation" && recenter != "reset-horizon")
                    throw new FormatException("Unsupported recenter operation.");
                if (!active && recenter != null && recenter != "false") throw new FormatException("Recenter requires enabled VR.");
                if (camera != null && !active) throw new FormatException("Camera adjustment requires enabled VR.");
                var command=new SessionCommand { Revision=number, Enabled=active, Recenter=recenter == "false" ? null : recenter,
                    Camera=camera == null ? null : CameraOffset.Parse(camera) };
                if (renderScale!=null || components!=null)
                {
                    if (!active || recenter!=null || camera!=null || units!=null || tilt!=null ||
                        panelPlacement!=null || extension!=null || approval!=null || (renderScale!=null && components!=null))
                        throw new FormatException("Live reload requires a standalone enabled command.");
                    command.RenderScale=renderScale;
                    command.Components=components;
                }
                if (extension!=null || approval!=null)
                {
                    bool pinned = extension=="lua-load" || extension=="lua-reload";
                    if (extension!="inspect" && extension!="attachment-save" && extension!="attachment-reload" &&
                        extension!="attachment-detach" && !pinned && extension!="lua-disable" && extension!="lua-status" &&
                        extension!="editor-enable" && extension!="editor-disable" && extension!="editor-status" &&
                        extension!="editor-cancel" && extension!="editor-world" && extension!="editor-left" &&
                        extension!="editor-right" && extension!="editor-head" && extension!="editor-translate" &&
                        extension!="editor-rotate" && extension!="editor-scale" &&
                        extension!="editor-pin" && extension!="editor-unpin" && extension!="editor-clear-pins" &&
                        extension!="context-snapshot" && extension!="scene-query" && extension!="capture-eyes" &&
                        extension!="record-start" && extension!="record-stop")
                        throw new FormatException("Unsupported session extension operation.");
                    if (!active || recenter!=null || camera!=null || units!=null || tilt!=null || panelPlacement!=null ||
                        (pinned ? !ValidExtensionApproval(approval) : approval!=null))
                        throw new FormatException("Invalid standalone extension command or approval.");
                    command.Extension=extension;
                    command.ExtensionApproval=approval;
                }
                if (panelPlacement!=null)
                {
                    if (!active || command.NeedsPose || units!=null || tilt!=null)
                        throw new FormatException("Panel placement requires an enabled placement-only command.");
                    command.PanelPlacement=PanelPlacementSettings.ParseDefault(panelPlacement);
                }
                if (units!=null || tilt!=null)
                {
                    if (!active || trackingStatus.Length==0) throw new FormatException("Tracking changes require enabled VR and a launch profile.");
                    if (units!=null)
                    {
                        float scale;
                        if (!Single.TryParse(units,NumberStyles.Float,CultureInfo.InvariantCulture,out scale)
                            || !(scale>0) || Single.IsInfinity(scale)) throw new FormatException("Invalid units_per_meter.");
                        command.Units=scale;
                    }
                    if (tilt!=null)
                    {
                        if (tilt!="true" && tilt!="false") throw new FormatException("Invalid retain_game_tilt.");
                        command.Tilt=tilt=="true";
                    }
                }
                return command;
            }
            catch (Exception ex) { LastError="command: " + ex.Message; return null; }
        }

        static bool ValidExtensionApproval(string value)
        {
            if (value==null || value.Length!=64) return false;
            foreach (char c in value)
                if ((c<'0' || c>'9') && (c<'a' || c>'f')) return false;
            return true;
        }

        static bool TryGuid(string value, out Guid result)
        {
            try { result=new Guid(value); return true; }
            catch { result=Guid.Empty; return false; }
        }
        internal bool IsPendingRevision(long revision)
        {
            return revision>AcknowledgedRevision && revision>cancelledRevision;
        }

        // The command file persists until the next request. Dropping the reference
        // alone would let the next poll restart VR after a manual stop or fault.
        internal bool CancelPendingEnable(ref SessionCommand pending)
        {
            if (pending==null || !pending.Enabled) return false;
            cancelledRevision=Math.Max(cancelledRevision,pending.Revision);
            pending=null;
            return true;
        }

        public void Acknowledge(SessionCommand command)
        {
            if (command.PanelPlacement.HasValue) ApplyPanelPlacement(command.PanelPlacement.Value);
            AcknowledgedRevision=command.Revision;
            extensionStatus=null;
            reloadError=null;
            LastError="";
        }

        internal void AcknowledgeReload(SessionCommand command, Exception failure)
        {
            Acknowledge(command);
            if (failure!=null)
            {
                reloadError=failure.GetType().Name+": "+failure.Message;
                LastError=reloadError;
            }
            else if (command.RenderScale!=null) scaleRevision=command.Revision;
            else componentRevision=command.Revision;
        }

        internal void AcknowledgeExtension(SessionCommand command, bool success, string detail)
        {
            Acknowledge(command);
            if (detail==null) detail="";
            var clean = new StringBuilder(Math.Min(detail.Length, 2048));
            for (int i=0; i<detail.Length && i<2048; ++i)
                clean.Append(Char.IsControl(detail[i]) ? ' ' : detail[i]);
            extensionStatus="\nextension_result: "+(success ? "ok" : "failed")+
                "\nextension_operation: "+Scalar(command.Extension)+"\nextension_detail: "+Scalar(clean.ToString());
        }
        static string Scalar(string value)
        {
            var sb = new StringBuilder((value == null ? 0 : value.Length) + 2);
            AppendScalar(sb, value);
            return sb.ToString();
        }
        static void AppendScalar(StringBuilder sb, string value)
        {
            sb.Append('\'');
            if (value != null)
            {
                for (int i = 0; i < value.Length; ++i)
                {
                    char c = value[i];
                    if (c == '\'') sb.Append("''");
                    else if (c == '\r' || c == '\n') sb.Append(' ');
                    else sb.Append(c);
                }
            }
            sb.Append('\'');
        }
        readonly StringBuilder statusBuilder = new StringBuilder(1024);
        readonly SessionTimeline timeline;
        ulong eyeSubmitGeneration, eyeSubmitFrame;
        int eyeSubmitStatus, leftSubmitError, rightSubmitError;

        internal void RecordEyeSubmission(ulong generation, ulong frame, int status, int left, int right)
        {
            eyeSubmitGeneration = generation;
            eyeSubmitFrame = frame;
            eyeSubmitStatus = status;
            leftSubmitError = left;
            rightSubmitError = right;
        }
        internal string CaptureCorrelationJson()
        {
            return Available ? timeline.CaptureCorrelationJson(AcknowledgedRevision) : "null";
        }
        internal void CameraSelected(int id,ulong generation,ulong frame,ulong pairs)
        {
            if(Available) timeline.Record("camera",id.ToString(CultureInfo.InvariantCulture),generation,frame,pairs,AcknowledgedRevision);
        }
        internal void UnityException(string message,ulong generation,ulong frame,ulong pairs)
        {
            if(!Available) return;
            string category="other";
            if(message!=null && message.StartsWith("NullReferenceException",StringComparison.Ordinal)) category="NullReferenceException";
            else if(message!=null && message.StartsWith("MissingReferenceException",StringComparison.Ordinal)) category="MissingReferenceException";
            timeline.Record("exception",category,generation,frame,pairs,AcknowledgedRevision);
        }
        public void Publish(DateTime now, string unityVersion, bool engineReady, bool runtimeReady, bool renderingActive,
            ulong submittedPairs, bool force, ulong generation=0, ulong frame=0, long calibrationCameraSelection=0)
        {
            if (!Available) return;
            if (Callbacks!=null)
            {
                engineReady=Callbacks.Ready;
                runtimeReady &= Callbacks.Running;
                renderingActive &= Callbacks.Running;
            }
            timeline.Observe(engineReady,runtimeReady,renderingActive,GameplayInputState,generation,frame,submittedPairs,AcknowledgedRevision);
            if (!force && now < nextStatus) return;
            timeline.Flush();
            nextStatus=now.AddSeconds(1);
            if (LastError.StartsWith("status: ")) LastError="";
            var sb = statusBuilder;
            sb.Length = 0;
            sb.Append("schema_version: 1\nrun_id: "); AppendScalar(sb, runId);
            sb.Append("\nprocess_id: ").Append(processIdText)
              .Append("\nunity_version: "); AppendScalar(sb, unityVersion);
            sb.Append("\nengine_ready: ").Append(engineReady ? "true" : "false")
              .Append(OpenXrFrame ? "\nruntime: 'openxr'\nruntime_ready: " : "\nruntime: 'openvr'\nruntime_ready: ").Append(runtimeReady ? "true" : "false")
              .Append("\nrendering_active: ").Append(renderingActive ? "true" : "false")
              .Append("\nsubmitted_pairs: ").Append(submittedPairs.ToString(CultureInfo.InvariantCulture))
              .Append("\nacknowledged_revision: ").Append(AcknowledgedRevision.ToString(CultureInfo.InvariantCulture));
            if (ApplicationQuit) sb.Append("\napplication_quit: true");
            if (AttachmentHost) sb.Append(AttachmentLoaded ? "\nattachment_host: loaded" : "\nattachment_host: empty");
            if (LuaHost) sb.Append("\nlua_host: available");
            if (extensionStatus!=null) sb.Append(extensionStatus);
            if (cancelledRevision>AcknowledgedRevision)
                sb.Append("\ncancelled_revision: ").Append(cancelledRevision.ToString(CultureInfo.InvariantCulture));
            sb.Append("\nlast_error: "); AppendScalar(sb, LastError);
            sb.Append("\ninitialization_error: "); AppendScalar(sb, InitializationError);
            if (FeatureSummary != null)
            {
                sb.Append("\nfeature_admission: ");
                AppendScalar(sb, FeatureSummary());
            }
            sb.Append("\ntimeline_total: ").Append(timeline.Total.ToString(CultureInfo.InvariantCulture))
              .Append("\ntimeline_written: ").Append(timeline.Written.ToString(CultureInfo.InvariantCulture))
              .Append("\ntimeline_dropped: ").Append(timeline.Dropped.ToString(CultureInfo.InvariantCulture))
              .Append("\ntimeline_write_failures: ").Append(timeline.Failures.ToString(CultureInfo.InvariantCulture))
              .Append('\n');
            if (Callbacks!=null) sb.Append(Callbacks.Status());
            if (GameplayInputState!=null) { sb.Append("gameplay_input_state: "); AppendScalar(sb, GameplayInputState); sb.Append('\n'); }
            if (CameraShortcutCount.HasValue)
            {
                sb.Append("camera_shortcut_count: ").Append(CameraShortcutCount.Value.ToString(CultureInfo.InvariantCulture))
                  .Append("\nstartup_camera_offset: "); AppendScalar(sb, startupCamera.ToString()); sb.Append('\n');
            }
            if (SpectatorMode != null) { sb.Append("spectator_mode: "); AppendScalar(sb, SpectatorMode); sb.Append('\n'); }
            if (DesktopSuppressionOverride != null)
                sb.Append("suppress_redundant_desktop_render: ").Append(DesktopSuppressionOverride).Append('\n');
            sb.Append("panel_placement: "); AppendScalar(sb, PanelPlacementSettings.FormatDefault(AppliedPanelPlacement)); sb.Append('\n');
            if (EyeNearClipLimitMeters != null)
            { sb.Append("eye_near_clip_limit_meters: "); AppendScalar(sb, EyeNearClipLimitMeters); sb.Append('\n'); }
            if (PoseCompletionWaitMs.HasValue)
                sb.Append("pose_completion_wait_ms: ").Append(PoseCompletionWaitMs.Value.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append(trackingStatus).Append(liveTrackingStatus)
              .Append("camera_offset: "); AppendScalar(sb, AppliedCamera.ToString()); sb.Append('\n');
            if (calibrationStatus!=null)
                sb.Append(calibrationStatus).Append("calibration_camera_selection: ")
                  .Append(calibrationCameraSelection.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (AppliedGamePreset.Length!=0) { sb.Append("game_preset: "); AppendScalar(sb, AppliedGamePreset); sb.Append('\n'); }
            if (AppliedRenderPreset.Length!=0) { sb.Append("render_preset: "); AppendScalar(sb, AppliedRenderPreset); sb.Append('\n'); }
            if (reloadError!=null)
            {
                sb.Append("reload_error: "); AppendScalar(sb,reloadError); sb.Append('\n');
            }
            if (ReadLiveComponents!=null) ReadLiveComponents();
            if (LiveSettings.Count!=0)
            {
                sb.Append("component_revision: ").Append(componentRevision.ToString(CultureInfo.InvariantCulture)).Append('\n');
                foreach (var pair in LiveSettings)
                {
                    if (!StartupSettings.ContainsKey(pair.Key)) StartupSettings.Add(pair.Key,pair.Value);
                    sb.Append("startup_").Append(pair.Key).Append(": ").Append(Scalar(StartupSettings[pair.Key])).Append('\n');
                    sb.Append("live_").Append(pair.Key).Append(": ").Append(Scalar(pair.Value)).Append('\n');
                }
            }
            if (EyeTarget!=null && StartupRenderScale!=null)
                sb.Append("startup_Rendering_RenderScale: '").Append(StartupRenderScale)
                  .Append("'\nlive_Rendering_RenderScale: '").Append(EyeTarget.Scale)
                  .Append("'\nrender_scale_revision: ").Append(scaleRevision.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (EyeTarget!=null)
                sb.Append("render_scale: '").Append(EyeTarget.Scale)
                  .Append("'\nrecommended_width: ").Append(EyeTarget.RecommendedWidth.ToString(CultureInfo.InvariantCulture))
                  .Append("\nrecommended_height: ").Append(EyeTarget.RecommendedHeight.ToString(CultureInfo.InvariantCulture))
                  .Append("\neye_width: ").Append(EyeTarget.Width.ToString(CultureInfo.InvariantCulture))
                  .Append("\neye_height: ").Append(EyeTarget.Height.ToString(CultureInfo.InvariantCulture)).Append('\n');
            if (!OpenXrFrame && eyeSubmitGeneration != 0)
                sb.Append("eye_submit_generation: ").Append(eyeSubmitGeneration.ToString(CultureInfo.InvariantCulture))
                  .Append("\neye_submit_frame: ").Append(eyeSubmitFrame.ToString(CultureInfo.InvariantCulture))
                  .Append("\neye_submit_status: ").Append(eyeSubmitStatus.ToString(CultureInfo.InvariantCulture))
                  .Append("\nleft_submit_error: ").Append(leftSubmitError.ToString(CultureInfo.InvariantCulture))
                  .Append("\nright_submit_error: ").Append(rightSubmitError.ToString(CultureInfo.InvariantCulture)).Append('\n');
            string body = sb.ToString();
            if (Files!=null)
            {
                string error=Files.Publish(body);
                if (error!=null) LastError="status: "+error;
            }
            else
            {
                try { WriteStatus(body); }
                catch (Exception ex) { LastError="status: " + ex.Message; }
            }
        }
        void WriteStatus(string body)
        {
            string destination=statusPath, temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temporary,body,Utf8NoBom);
                ReplaceStatus(temporary,destination);
            }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
        }
        static void ReplaceStatus(string temporary,string destination)
        {
            // Windows readers/AV can briefly deny delete sharing. Retry only atomic
            // replacement; exhaustion leaves the previous complete heartbeat intact.
            for (int attempt=0;;++attempt)
            {
                try
                {
                    if (File.Exists(destination)) File.Replace(temporary,destination,null); else File.Move(temporary,destination);
                    return;
                }
                catch (IOException) { if (attempt>=3) throw; }
                catch (UnauthorizedAccessException) { if (attempt>=3) throw; }
                Thread.Sleep(5 << attempt);
            }
        }
    }

    // Only immutable file contents cross threads. Never hold the lock during
    // disk I/O. One read and one ordered writer bound the work even on a stall.
    internal sealed class SessionFiles
    {
        readonly Func<string> read;
        readonly Action<string> write;
        readonly WaitCallback readCallback, writeCallback;
        readonly object gate=new object();
        bool reading,writing;
        long maxReadTicks,maxWriteTicks;
        int reads,writes;
        internal string Timing()
        {
            lock(gate) return String.Format(CultureInfo.InvariantCulture,
                "SESSION_IO reads={0} writes={1} maxReadMs={2:F3} maxWriteMs={3:F3}",
                reads,writes,maxReadTicks*1000.0/Stopwatch.Frequency,maxWriteTicks*1000.0/Stopwatch.Frequency);
        }
        string command,pending,writeError;
        Exception readError;
        internal SessionFiles(Func<string> read,Action<string> write)
        {
            this.read=read; this.write=write;
            readCallback=Read; writeCallback=Write;
        }

        internal bool Poll(bool due,out string content)
        {
            lock(gate)
            {
                content=command;
                command=null;
                if(readError!=null)
                {
                    var error=readError; readError=null;
                    throw error;
                }
                if(!due || reading) return false;
                reading=ThreadPool.QueueUserWorkItem(readCallback);
                return reading;
            }
        }

        void Read(object state)
        {
            string result=null;
            Exception failure=null;
            long start=0;
            bool completed=false;
            try
            {
                start=Stopwatch.GetTimestamp();
                try { result=read(); }
                catch(ThreadAbortException)
                {
#if !NETCOREAPP
                    try { Thread.ResetAbort(); } catch {}
#endif
                    return;
                }
                catch(Exception ex) { failure=ex; }
                completed=true;
            }
            catch(ThreadAbortException)
            {
#if !NETCOREAPP
                try { Thread.ResetAbort(); } catch {}
#endif
            }
            catch {}
            finally
            {
                long elapsed=start!=0 ? Stopwatch.GetTimestamp()-start : 0;
                lock(gate)
                {
                    if(completed)
                    {
                        ++reads;
                        maxReadTicks=Math.Max(maxReadTicks,elapsed);
                        command=result; readError=failure;
                    }
                    reading=false;
                    Monitor.PulseAll(gate);
                }
            }
        }

        internal string Publish(string body)
        {
            lock(gate)
            {
                // A newer full heartbeat supersedes an unsent snapshot. Never
                // let a slow earlier write replace a later acknowledgement.
                pending=body;
                if(!writing) writing=ThreadPool.QueueUserWorkItem(writeCallback);
                if(!writing) return "Cannot queue status writer.";
                string error=writeError; writeError=null;
                return error;
            }
        }

        void Write(object state)
        {
            bool released=false;
            string terminalError=null;
            try
            {
                while(true)
                {
                    string body;
                    lock(gate)
                    {
                        body=pending; pending=null;
                        if(body==null)
                        {
                            try {}
                            finally
                            {
                                writing=false;
                                released=true;
                                Monitor.PulseAll(gate);
                            }
                            return;
                        }
                    }
                    long start=Stopwatch.GetTimestamp();
                    try { write(body); }
                    catch(ThreadAbortException)
                    {
                        terminalError="Status write aborted.";
#if !NETCOREAPP
                        try { Thread.ResetAbort(); } catch {}
#endif
                        return;
                    }
                    catch(Exception ex) { lock(gate) writeError=ex.Message; }
                    long elapsed=Stopwatch.GetTimestamp()-start;
                    lock(gate)
                    {
                        ++writes;
                        maxWriteTicks=Math.Max(maxWriteTicks,elapsed);
                    }
                }
            }
            catch(ThreadAbortException)
            {
                terminalError="Status write aborted.";
#if !NETCOREAPP
                try { Thread.ResetAbort(); } catch {}
#endif
            }
            catch(Exception ex)
            {
                terminalError=ex.Message;
            }
            finally
            {
                if(!released)
                {
                    lock(gate)
                    {
                        if(terminalError!=null && writeError==null) writeError=terminalError;
                        writing=false;
                        Monitor.PulseAll(gate);
                    }
                }
            }
        }

        internal bool Flush(int timeoutMs)
        {
            long deadline=Stopwatch.GetTimestamp()+(long)Math.Max(0,timeoutMs)*Stopwatch.Frequency/1000L;
            lock(gate)
            {
                while(writing || reading)
                {
                    long remainingTicks=deadline-Stopwatch.GetTimestamp();
                    if(remainingTicks<=0) break;
                    int waitMs=(int)Math.Min(int.MaxValue,Math.Max(1L,remainingTicks*1000L/Stopwatch.Frequency));
                    Monitor.Wait(gate,waitMs);
                }
                return !writing && !reading && pending==null && writeError==null;
            }
        }
    }
    internal sealed class QuickProfileClient
    {
        readonly string requestPath, responsePath, run;
        string pending, digest;
        DateTime nextPoll, deadline;
        internal string Status = "REVIEW LIVE";
        internal string Values = "", ScaleValues = "", SlotValues = "";
        internal string[] RestartRows { get; private set; }
        internal bool Pending { get { return pending != null; } }
        internal bool CanApply { get; private set; }
        internal bool CanSave { get; private set; }
        internal bool CanToggle { get; private set; }
        internal bool CanScaleUp { get; private set; }
        internal bool CanScaleDown { get; private set; }

        internal QuickProfileClient(string directory, string run)
        {
            requestPath = Path.Combine(directory, "quick-profile-request");
            responsePath = Path.Combine(directory, "quick-profile-response");
            this.run = run;
        }

        internal void Send(string action)
        {
            if (pending != null || (action == "apply" && !CanApply) || (action == "save" && !CanSave) || (action == "toggle" && !CanToggle) || (action == "slot-next" && !CanToggle) ||
                (action == "scale-up" && !CanScaleUp) || (action == "scale-down" && !CanScaleDown)) return;
            var id = Guid.NewGuid().ToString("N");
            var temp = requestPath + "." + id;
            // A failed refresh must not leave a previous review actionable.
            CanApply = CanSave = CanToggle = CanScaleUp = CanScaleDown = false;
            if (action == "restart") RestartRows = null;
            try
            {
                File.WriteAllText(temp, run + "|" + id + "|" + action + "|" + ((action == "review" || action == "restart") ? "-" : digest));
                File.Move(temp, requestPath);
                pending = id;
                deadline = DateTime.UtcNow.AddSeconds(8);
                Status = "PENDING";
            }
            catch (IOException) { Status = "UNAVAILABLE"; }
            catch (UnauthorizedAccessException) { Status = "UNAVAILABLE"; }
            finally
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        static bool ReadScale(string value, out float scale)
        {
            return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out scale) &&
                scale > 0 && !float.IsInfinity(scale);
        }

        static string ScaleText(float scale) { return scale.ToString("G4", CultureInfo.InvariantCulture); }

        static bool IsSlot(string value, bool custom)
        {
            return value == "0" || value == "1" || value == "2" || value == "3" || (custom && value == "custom");
        }
        static string[] ReadRestartRows(string[] response)
        {
            if (response[2] != "restart_required" && response[2] != "live_pending" && response[2] != "unchanged")
                return null;
            var labels = new[] { "RENDER SCALE", "NEAR CLIP", "SLOT 1 POS", "SLOT 2 POS", "SLOT 3 POS" };
            var rows = new string[labels.Length];
            try
            {
                for (int i = 0; i < labels.Length; i++)
                {
                    string current = RestartValue(i, response[3 + 2 * i]);
                    string saved = RestartValue(i, response[4 + 2 * i]);
                    if (current == null || saved == null) return null;
                    rows[i] = labels[i] + "  LOADED " + current + "  SAVED " + saved;
                }
            }
            catch (ArgumentException) { return null; }
            catch (FormatException) { return null; }
            return rows;
        }

        static string RestartValue(int setting, string value)
        {
            if (setting >= 2) return CameraOffset.Parse("custom:" + value).Millimeters;
            if (value == "plugin" || (setting == 0 && value == "auto")) return value.ToUpperInvariant();
            float number;
            return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                number >= 0 && !float.IsInfinity(number) ? ScaleText(number) : null;
        }
        internal void Poll()
        {
            if (pending == null) return;
            var now = DateTime.UtcNow;
            if (now < nextPoll) return;
            nextPoll = now.AddMilliseconds(200);
            try
            {
                var info = new FileInfo(responsePath);
                if (info.Exists && info.Length <= 256 && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    var response = File.ReadAllText(responsePath).Split('|');
                    if (response.Length >= 2 && response[0] == pending)
                    {
                        pending = null;
                        float scale, savedScale;
                        if (response.Length == 13 && response[1] == "restart")
                        {
                            RestartRows = ReadRestartRows(response);
                            Status = RestartRows == null ? "UNAVAILABLE" :
                                response[2] == "restart_required" ? "SAVED CHANGES REQUIRE RESTART" : "LOADED AND SAVED SETTINGS";
                            return;
                        }
                        if (response.Length == 9 && (response[1] == "live_pending" || response[1] == "unchanged" ||
                            response[1] == "restart_required") && response[2].Length == 64 &&
                            (response[3] == "true" || response[3] == "false") &&
                            (response[6] == "true" || response[6] == "false") &&
                            ReadScale(response[4], out scale) && ReadScale(response[7], out savedScale) && IsSlot(response[5], true) && IsSlot(response[8], false))
                        {
                            // The wire layout is status, digest, three current fields, then three saved fields.
                            digest = response[2];
                            Values = "TILT NOW " + (response[3] == "true" ? "ON" : "OFF") +
                                "  SAVED " + (response[6] == "true" ? "ON" : "OFF");
                            ScaleValues = "WORLD SCALE NOW " + ScaleText(scale) + "  SAVED " + ScaleText(savedScale);
                            SlotValues = "LOADED SLOT NOW " + response[5].ToUpperInvariant() + "  SAVED " + response[8];
                            CanApply = response[1] == "live_pending";
                            CanToggle = response[1] == "unchanged" || CanApply;
                            CanSave = CanApply && response[5] != "custom";
                            CanScaleDown = CanToggle && scale > .1f;
                            CanScaleUp = CanToggle && scale < 10f;
                            Status = response[1] == "restart_required" ? "REQUIRES GAME RESTART" :
                                CanApply ? "LIVE CHANGES PENDING" : "LIVE MATCHES SAVED";
                        }
                        else
                        {
                            Values = ScaleValues = SlotValues = "";
                            Status = response[1] == "applied" ? "LIVE APPLIED" :
                                response[1] == "saved" ? "LIVE SETTINGS SAVED" : "REVIEW AGAIN";
                        }
                        return;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            if (now >= deadline)
            {
                pending = null;
                Values = ScaleValues = SlotValues = "";
                Status = "RESULT UNKNOWN";
            }
        }
    }
}
