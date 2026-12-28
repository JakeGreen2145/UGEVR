using System;

namespace Ugevr.Il2CppVrSessionTests
{
    static class Program
    {
        static int Main(string[] args)
        {
            if (args.Length < 21)
            {
                Console.Error.WriteLine(
                    "Usage: Il2CppVrSession.exe <stereoDll> <ciDll> <rigDll> <sceneDll> <depthDll> <audioDll> <timeDll> " +
                    "<stereoMock2021> <ciMock2021> <rigMock2021> <sceneMock2021> <depthMock2021> <audioMock2021> <timeMock2021> " +
                    "<stereoMock6000> <ciMock6000> <rigMock6000> <sceneMock6000> <depthMock6000> <audioMock6000> <timeMock6000>");
                return 2;
            }

            try
            {
                using (var direct = new SessionFixture(args, isUnity6000: false)) direct.RunSuite();
                using (var injected = new SessionFixture(args, isUnity6000: true)) injected.RunSuite();
                using (var direct = new SessionFixture(args, isUnity6000: false)) direct.RunBootstrapSuite();
                using (var injected = new SessionFixture(args, isUnity6000: true)) injected.RunBootstrapSuite();
                Console.WriteLine("All Il2CppVrSessionOrchestrator + Il2CppVrRuntimeBootstrap 7-DLL live C#->C++ tests passed (Direct 2018-2023 + Unity 6000 _Injected)");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }
    }
}
