using System;
using System.IO;
using Ugevr;

static class RawBitmapStorageChecks
{
    internal static void Run(Action<bool,string> check)
    {
        if(!OperatingSystem.IsWindows()) return;
        var temp=Directory.CreateTempSubdirectory();
        try
        {
            string config=Path.Combine(temp.FullName,"root.txt");
            string evidence=temp.CreateSubdirectory("session").FullName;
            string id=Guid.NewGuid().ToString("D");
            check(RawBitmapStorage.Configure(evidence,id,config)==evidence,"Unconfigured installation retains local captures");
            string root=Path.Combine(temp.FullName,"raw");
            File.WriteAllText(config,root);
            string external=RawBitmapStorage.Configure(evidence,id,config);
            check(external==Path.Combine(root,id) && Directory.Exists(external) &&
                File.ReadAllText(Path.Combine(evidence,"raw-bmp-directory.txt"))==external,
                "Per-run external bitmap folder and reader pointer");
            string blocked=Path.Combine(temp.FullName,"unavailable");
            File.WriteAllText(blocked,"blocked");
            File.WriteAllText(config,blocked);
            bool refused=false;
            try { RawBitmapStorage.Configure(evidence,id,config); }
            catch(IOException) { refused=true; }
            check(refused,"Unavailable bitmap store cannot fall back to the session disk");
        }
        finally { temp.Delete(true); }
    }
}
