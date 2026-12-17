using System;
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
        public bool ChangesTracking { get { return Units.HasValue || Tilt.HasValue; } }
        public bool NeedsPose { get { return Recenter!=null || Camera!=null || ChangesTracking; } }
    }

    // Flat protocol only. No YAML library, dynamic code, file inclusion or object binding.
    public sealed class InjectorSession
    {
        readonly string directory;
        readonly string runId;
        readonly int processId;
        DateTime nextPoll = DateTime.MinValue, nextStatus = DateTime.MinValue;
        public long AcknowledgedRevision;
        public EyeTargetSize EyeTarget;
        public string AppliedGamePreset = "";
        public string AppliedRenderPreset = "";
        public ulong? CameraShortcutCount;
        public string GameplayInputState;
        readonly CameraOffset startupCamera = CameraOffset.Default;
        public CameraOffset AppliedCamera = CameraOffset.Default;
        string trackingStatus = "";
        string liveTrackingStatus = "";
        public void ApplyTracking(SessionCommand command, ref double units, ref bool tilt)
        {
            if (!command.ChangesTracking) return;
            if (command.Units.HasValue) units=command.Units.Value;
            if (command.Tilt.HasValue) tilt=command.Tilt.Value;
            liveTrackingStatus="tracking_revision: "+command.Revision.ToString(CultureInfo.InvariantCulture)+
                "\nlive_Tracking_UnitsPerMeter: "+Scalar(((float)units).ToString("R",CultureInfo.InvariantCulture))+
                "\nlive_Tracking_RetainGamePitchAndRoll: "+(tilt?"true":"false")+"\n";
        }
        public bool ApplyStartupTracking(ref double unitsPerMeter, ref bool retainTilt)
        {
            if (!Available) return false;
            string units = Environment.GetEnvironmentVariable("UGEVR_TRACKING_UNITS");
            string tilt = Environment.GetEnvironmentVariable("UGEVR_TRACKING_TILT");
            if (units == null && tilt == null) return false;
            float scale;
            if (!Single.TryParse(units, NumberStyles.Float, CultureInfo.InvariantCulture, out scale)
                || Single.IsInfinity(scale) || !(scale > 0) || (tilt != "true" && tilt != "false"))
                throw new ArgumentException("Invalid or incomplete startup tracking profile.");
            unitsPerMeter = scale;
            retainTilt = tilt == "true";
            trackingStatus = "Tracking_UnitsPerMeter: " + Scalar(scale.ToString("R", CultureInfo.InvariantCulture)) +
                "\nTracking_RetainGamePitchAndRoll: " + tilt + "\n";
            return true;
        }
        public string LastError = "";
        // Terminal setup failure survives warning replacement and command acknowledgments.
        public string InitializationError = "";
        public bool Available { get { return directory != null; } }
        public InjectorSession(string runId, string directory, int processId)
        {
            Guid parsed;
            if (String.IsNullOrEmpty(runId) && String.IsNullOrEmpty(directory)) return;
            if (!TryGuid(runId, out parsed) || String.IsNullOrEmpty(directory) || !Path.IsPathRooted(directory))
                throw new ArgumentException("A session needs a GUID and an absolute directory.");
            this.runId = parsed.ToString("D");
            this.directory = Path.GetFullPath(directory);
            this.processId = processId;
            Directory.CreateDirectory(this.directory);
            timeline=new SessionTimeline(this.directory,this.runId,processId);
            string camera = Environment.GetEnvironmentVariable(CameraOffset.EnvironmentKey);
            if (camera != null) startupCamera = AppliedCamera = CameraOffset.Parse(camera);
        }

        public SessionCommand Poll(DateTime now)
        {
            if (!Available || now < nextPoll) return null;
            nextPoll = now.AddMilliseconds(250);
            string path = Path.Combine(directory, "command.txt");
            if (!File.Exists(path)) return null;
            try
            {
                byte[] bytes=new byte[4097];
                int count=0;
                using (var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete))
                {
                    while (count<bytes.Length)
                    {
                        int read=input.Read(bytes,count,bytes.Length-count);
                        if (read==0) break;
                        count+=read;
                    }
                }
                if (count>4096) throw new FormatException("Command exceeds 4096 bytes.");
                string content=new UTF8Encoding(false,true).GetString(bytes,0,count);
                string[] lines=content.Split('\n');
                string id = null, revision = null, enabled = null, recenter = null, camera = null;
                string units=null, tilt=null;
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
                        default: throw new FormatException("Unsupported command key: " + key);
                    }
                }
                Guid parsed;
                if (!TryGuid(id, out parsed) || parsed.ToString("D") != runId) throw new FormatException("Command run_id does not match this run.");
                long number;
                if (!Int64.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number <= 0)
                    throw new FormatException("Revision must be a positive integer.");
                if (number <= AcknowledgedRevision) return null;
                bool active;
                if (enabled == "true") active=true; else if (enabled == "false") active=false; else throw new FormatException("enabled must be true or false.");
                if (recenter != null && recenter != "true" && recenter != "position" && recenter != "yaw" && recenter != "height" && recenter != "false"
                    && recenter != "horizontal" && recenter != "horizon" && recenter != "rotation" && recenter != "reset-horizon")
                    throw new FormatException("Unsupported recenter operation.");
                if (camera != null && !active) throw new FormatException("Camera adjustment requires enabled VR.");
                var command=new SessionCommand { Revision=number, Enabled=active, Recenter=recenter == "false" ? null : recenter,
                    Camera=camera == null ? null : CameraOffset.Parse(camera) };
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

        static bool TryGuid(string value, out Guid result)
        {
            try { result=new Guid(value); return true; }
            catch { result=Guid.Empty; return false; }
        }
        public void Acknowledge(SessionCommand command) { AcknowledgedRevision=command.Revision; LastError=""; }
        static string Scalar(string value) { return "'" + (value ?? "").Replace("'", "''").Replace("\r", " ").Replace("\n", " ") + "'"; }
        readonly SessionTimeline timeline;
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
        public void Publish(DateTime now, string unityVersion, bool engineReady, bool runtimeReady, bool renderingActive, ulong submittedPairs, bool force, ulong generation=0, ulong frame=0)
        {
            if (!Available) return;
            timeline.Observe(engineReady,runtimeReady,renderingActive,GameplayInputState,generation,frame,submittedPairs,AcknowledgedRevision);
            if (!force && now < nextStatus) return;
            timeline.Flush();
            nextStatus=now.AddSeconds(1);
            if (LastError.StartsWith("status: ")) LastError="";
            string body = "schema_version: 1\nrun_id: " + Scalar(runId) + "\nprocess_id: " + processId.ToString(CultureInfo.InvariantCulture) +
                "\nunity_version: " + Scalar(unityVersion) + "\nengine_ready: " + engineReady.ToString().ToLowerInvariant() +
                "\nruntime: 'openvr'\nruntime_ready: " + runtimeReady.ToString().ToLowerInvariant() +
                "\nrendering_active: " + renderingActive.ToString().ToLowerInvariant() +
                "\nsubmitted_pairs: " + submittedPairs.ToString(CultureInfo.InvariantCulture) +
                "\nacknowledged_revision: " + AcknowledgedRevision.ToString(CultureInfo.InvariantCulture) +
                "\nlast_error: " + Scalar(LastError) +
                "\ninitialization_error: " + Scalar(InitializationError) + "\n";
            body+=String.Format(CultureInfo.InvariantCulture,
                "timeline_total: {0}\ntimeline_written: {1}\ntimeline_dropped: {2}\ntimeline_write_failures: {3}\n",
                timeline.Total,timeline.Written,timeline.Dropped,timeline.Failures);
            if (GameplayInputState!=null) body+="gameplay_input_state: "+Scalar(GameplayInputState)+"\n";
            if (CameraShortcutCount.HasValue)
                body+="camera_shortcut_count: "+CameraShortcutCount.Value.ToString(CultureInfo.InvariantCulture)+"\n"+
                    "startup_camera_offset: "+Scalar(startupCamera.ToString())+"\n";
            body+=trackingStatus+liveTrackingStatus+"camera_offset: "+Scalar(AppliedCamera.ToString())+"\n";
            if (AppliedGamePreset.Length!=0) body+="game_preset: "+Scalar(AppliedGamePreset)+"\n";
            if (AppliedRenderPreset.Length!=0) body+="render_preset: "+Scalar(AppliedRenderPreset)+"\n";
            if (EyeTarget!=null)
                body+=String.Format(CultureInfo.InvariantCulture,
                    "render_scale: '{0}'\nrecommended_width: {1}\nrecommended_height: {2}\neye_width: {3}\neye_height: {4}\n",
                    EyeTarget.Scale,EyeTarget.RecommendedWidth,EyeTarget.RecommendedHeight,EyeTarget.Width,EyeTarget.Height);
            string destination=Path.Combine(directory,"injector-status.yaml"), temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temporary,body,new UTF8Encoding(false));
                ReplaceStatus(temporary,destination);
            }
            catch (Exception ex) { LastError="status: " + ex.Message; }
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
}
