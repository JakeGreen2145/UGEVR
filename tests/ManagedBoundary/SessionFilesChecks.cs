using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Ugevr;

static class SessionFilesChecks
{
    public static void Run(Action<bool,string> check)
    {
        using var reading=new ManualResetEventSlim();
        using var writing=new ManualResetEventSlim();
        using var release=new ManualResetEventSlim();
        var writes=new List<string>();
        int reads=0;
        var files=new SessionFiles(() =>
        {
            Interlocked.Increment(ref reads);
            reading.Set();
            if(!release.Wait(5000)) throw new TimeoutException();
            return "command";
        }, body =>
        {
            writing.Set();
            if(!release.Wait(5000)) throw new TimeoutException();
            writes.Add(body);
        });
        try
        {
            check(files.Poll(true,out var command) && command==null && reading.Wait(5000),"Read queued independently");
            check(!files.Poll(true,out command) && command==null,"No overlapping reads");
            check(files.Publish("first")==null && writing.Wait(5000),"Status progresses during slow command read");
            files.Publish("second");
            files.Publish("final");
            check(!files.Flush(1),"Blocked status is not reported flushed");
        }
        finally { release.Set(); }
        check(files.Flush(5000) && String.Join(",",writes)=="first,final","Latest complete status wins after slow write");
        check(!files.Poll(false,out var commandAfterFlush) && commandAfterFlush=="command" && reads==1,
              "Flush also waits for in-flight background read");
        check(!files.Poll(false,out var consumed) && consumed==null,"Read result consumed once");

        // Verify Flush waits for a read-only in-flight poll with no pending writes.
        using var readOnlyStarted=new ManualResetEventSlim();
        using var readOnlyRelease=new ManualResetEventSlim();
        var readOnlyFiles=new SessionFiles(() =>
        {
            readOnlyStarted.Set();
            if(!readOnlyRelease.Wait(5000)) throw new TimeoutException();
            return "late-command";
        }, _ => {});
        try
        {
            check(readOnlyFiles.Poll(true,out var pending) && pending==null && readOnlyStarted.Wait(5000),
                "Read-only background poll started");
            check(!readOnlyFiles.Flush(1),"Flush reports pending while background read is still active");
        }
        finally { readOnlyRelease.Set(); }
        check(readOnlyFiles.Flush(5000),"Flush completes once background read exits");
        check(!readOnlyFiles.Poll(false,out var lateValue) && lateValue=="late-command",
            "Completed background read is available immediately after Flush");

        // Stress rapid Publish/Flush across consecutive idle worker exits to ensure
        // an exiting worker never clobbers a newly queued writer's ownership or overlaps writes.
        int activeWriters=0, maxConcurrentWriters=0, completedWrites=0;
        var rapidFiles=new SessionFiles(() => null, _ =>
        {
            int current=Interlocked.Increment(ref activeWriters);
            int observed;
            do { observed=Volatile.Read(ref maxConcurrentWriters); }
            while(current>observed && Interlocked.CompareExchange(ref maxConcurrentWriters,current,observed)!=observed);
            Thread.SpinWait(500);
            Interlocked.Increment(ref completedWrites);
            Interlocked.Decrement(ref activeWriters);
        });
        for(int i=0;i<64;++i)
        {
            check(rapidFiles.Publish("burst-"+i)==null,"Rapid publish "+i+" queues cleanly");
            check(rapidFiles.Flush(5000),"Rapid flush "+i+" waits for completion");
            check(Volatile.Read(ref activeWriters)==0,"No active writer remains after Flush "+i);
        }
        check(maxConcurrentWriters==1 && completedWrites==64,
            "Single-ordered-writer invariant holds across 64 idle exits (maxConcurrent="+maxConcurrentWriters+" completed="+completedWrites+")");

        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var id=Guid.NewGuid().ToString("D");
            var session=new InjectorSession(id,dir.FullName,1234);
            session.UseBackgroundFiles();
            var now=DateTime.UtcNow;
            var path=Path.Combine(dir.FullName,"command.txt");
            File.WriteAllText(path,"run_id="+Guid.NewGuid()+"\nrevision=1\nenabled=true\n");
            session.Poll(now);
            check(SpinWait.SpinUntil(() => session.Poll(now)==null && session.LastError.Contains("run_id"),5000),
                "Background read still rejects foreign command");
            File.WriteAllText(path,"run_id="+id+"\nrevision=2\nenabled=false\n");
            now=now.AddSeconds(1);
            SessionCommand result=null;
            check(SpinWait.SpinUntil(() => (result=session.Poll(now))!=null,5000) && !result.Enabled &&
                result.Revision==2 && session.AcknowledgedRevision==0,"Background disable waits for actual apply");
            session.Acknowledge(result);
            session.Publish(now,"test",true,true,false,42,true);
            check(session.Files.Flush(5000) && File.ReadAllText(Path.Combine(dir.FullName,"injector-status.yaml"))
                .Contains("acknowledged_revision: 2"),"Asynchronous acknowledgement reaches disk");
            var xr = new InjectorSession(id,dir.FullName,1234) {
                OpenXrFrame=true, EyeTarget=new EyeTargetSize(1540,1600,"1",8192)
            };
            xr.Publish(now,"test",true,true,true,3,true);
            var status=File.ReadAllText(Path.Combine(dir.FullName,"injector-status.yaml"));
            check(status.Contains("runtime: 'openxr'") && status.Contains("eye_width: 1540") &&
                status.Contains("submitted_pairs: 3"),"Frame OpenXR heartbeat identifies runtime and native dimensions");
            int attempt=0;
            session.Files=new SessionFiles(() =>
            {
                if(++attempt==1) return "run_id="+id+"\nrevision=2\nenabled=true\n";
                throw new IOException("read failure");
            }, _ => {});
            bool repeated=false;
            check(SpinWait.SpinUntil(() => {
                now=now.AddSeconds(1);
                if(session.Poll(now)!=null) repeated=true;
                return session.LastError.Contains("read failure");
            },5000) && !repeated,"Stale command ignored and subsequent read error reported");
        }
        finally { dir.Delete(true); }
    }
}
