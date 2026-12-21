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
        static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        readonly Entry[] entries=new Entry[Capacity];
        readonly StringBuilder flushBuilder=new StringBuilder(2048);
        readonly string destination,runId,pidText,startUtcText,freqText,mvidText;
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
            var inv=CultureInfo.InvariantCulture;
            pidText=pid.ToString(inv);
            startUtcText=startUtc.ToString("o",inv);
            freqText=Stopwatch.Frequency.ToString(inv);
            mvidText=typeof(SessionTimeline).Module.ModuleVersionId.ToString();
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
                var body=flushBuilder;
                body.Length=0;
                body.Append("schema_version: 1\nrun_id: '").Append(runId)
                    .Append("'\nprocess_id: ").Append(pidText)
                    .Append("\nclock: 'stopwatch'\nstart_utc: '").Append(startUtcText)
                    .Append("'\nticks_per_second: ").Append(freqText)
                    .Append("\ncapture_correlation_version: 1\nadapter_mvid: '").Append(mvidText)
                    .Append("'\nruntime: 'openvr'\ncompositor_timing: null\nstreaming_timing: null\ncapacity: 128\ntotal: ")
                    .Append(total.ToString(inv))
                    .Append("\ndropped: ").Append(Dropped.ToString(inv))
                    .Append("\nwrite_failures: ").Append(failures.ToString(inv))
                    .Append("\nevents:\n");
                for(long n=Dropped;n<total;n++)
                {
                    Entry e=entries[n%Capacity];
                    body.Append("  - sequence: ").Append(e.Sequence.ToString(inv))
                        .Append("\n    ticks: ").Append(e.Ticks.ToString(inv))
                        .Append("\n    kind: '").Append(e.Kind)
                        .Append("'\n    value: '").Append(e.Value)
                        .Append("'\n    generation: ").Append(e.Generation.ToString(inv))
                        .Append("\n    frame: ").Append(e.Frame.ToString(inv))
                        .Append("\n    submitted_pairs: ").Append(e.Pairs.ToString(inv))
                        .Append("\n    revision: ").Append(e.Revision.ToString(inv))
                        .Append('\n');
                }
                File.WriteAllText(tmp,body.ToString(),Utf8NoBom);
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
