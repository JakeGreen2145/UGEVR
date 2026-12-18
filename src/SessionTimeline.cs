using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Ugevr
{
    // Unity main thread only. Store transitions, never a log stream or a frame trace.
    internal sealed class SessionTimeline
    {
        const int Capacity=128;
        struct Entry
        {
            public long Sequence, Ticks, Revision;
            public ulong Generation, Frame, Pairs;
            public string Kind, Value;
        }
        readonly Entry[] entries=new Entry[Capacity];
        readonly string destination,runId;
        readonly int pid;
        readonly DateTime startUtc=DateTime.UtcNow;
        readonly long origin=Stopwatch.GetTimestamp();
        long total,written,failures,lastRevision=-1;
        string lastInput;
        int lastState=-1;
        internal long Total {get {return total;}}
        internal long Dropped {get {return Math.Max(0L,total-Capacity);}}
        internal long Failures {get {return failures;}}
        internal long Written {get {return written;}}

        internal SessionTimeline(string directory,string runId,int pid)
        {
            destination=Path.Combine(directory,"injector-timeline.yaml");
            this.runId=runId;
            this.pid=pid;
        }
        internal string CaptureCorrelationJson(long revision)
        {
            return String.Format(CultureInfo.InvariantCulture,
                "{{\"version\":1,\"capability\":\"stereo_capture\",\"runId\":\"{0}\",\"processId\":{1},"+
                "\"adapterMvid\":\"{2}\",\"runtime\":\"openvr\",\"revision\":{3},"+
                "\"clock\":\"stopwatch\",\"startUtc\":\"{4:o}\",\"ticksPerSecond\":{5},\"ticks\":{6}}}",
                runId,pid,typeof(SessionTimeline).Module.ModuleVersionId,revision,startUtc,
                Stopwatch.Frequency,Stopwatch.GetTimestamp()-origin);
        }
        internal void Record(string kind,string value,ulong generation,ulong frame,ulong pairs,long revision)
        {
            entries[total%Capacity]=new Entry {Sequence=total+1,Ticks=Stopwatch.GetTimestamp()-origin,
                Kind=kind,Value=value,Generation=generation,Frame=frame,Pairs=pairs,Revision=revision};
            ++total;
        }
        internal void Observe(bool ready,bool runtime,bool rendering,string input,ulong generation,ulong frame,ulong pairs,long revision)
        {
            int state=(ready?1:0)|(runtime?2:0)|(rendering?4:0);
            if(state!=lastState || revision!=lastRevision)
            {
                Record("session",rendering?"rendering":runtime?"runtime_ready":ready?"engine_ready":"starting",
                    generation,frame,pairs,revision);
                lastState=state;
                lastRevision=revision;
            }
            if(input==null && lastInput==null) return;
            switch(input)
            {
                case "waiting": case "active": case "recovering": case "recovered": case "expired":
                case "releasing": case "disabled": case "stopped": case "cleanup_unconfirmed": break;
                default: input="unavailable";break;
            }
            if(input==lastInput) return;
            lastInput=input;
            Record("input",input,generation,frame,pairs,revision);
        }
        internal void Flush()
        {
            if(total==written) return;
            string tmp=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                var inv=CultureInfo.InvariantCulture;
                var body=new StringBuilder();
                body.AppendFormat(inv,"schema_version: 1\nrun_id: '{0}'\nprocess_id: {1}\nclock: 'stopwatch'\nstart_utc: '{2}'\nticks_per_second: {3}\n",
                    runId,pid,startUtc.ToString("o",inv),Stopwatch.Frequency);
                body.AppendFormat(inv,"capture_correlation_version: 1\nadapter_mvid: '{0}'\nruntime: 'openvr'\ncompositor_timing: null\nstreaming_timing: null\n",
                    typeof(SessionTimeline).Module.ModuleVersionId);
                body.AppendFormat(inv,"capacity: {0}\ntotal: {1}\ndropped: {2}\nwrite_failures: {3}\nevents:\n",
                    Capacity,total,Dropped,failures);
                for(long n=Dropped;n<total;n++)
                {
                    Entry e=entries[n%Capacity];
                    body.AppendFormat(inv,"  - sequence: {0}\n    ticks: {1}\n    kind: '{2}'\n    value: '{3}'\n    generation: {4}\n    frame: {5}\n    submitted_pairs: {6}\n    revision: {7}\n",
                        e.Sequence,e.Ticks,e.Kind,e.Value,e.Generation,e.Frame,e.Pairs,e.Revision);
                }
                File.WriteAllText(tmp,body.ToString(),new UTF8Encoding(false));
                // No retries on the frame thread. A later heartbeat retries a dirty snapshot.
                if(File.Exists(destination)) File.Replace(tmp,destination,null);
                else File.Move(tmp,destination);
                written=total;
            }
            catch(Exception) {++failures;}
            finally {try {if(File.Exists(tmp)) File.Delete(tmp);} catch(Exception) {}}
        }
    }
}
