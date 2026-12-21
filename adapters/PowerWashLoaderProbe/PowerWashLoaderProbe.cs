using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using BepInEx;
using BepInEx.IL2CPP;

namespace Ugevr.PowerWash
{
    [BepInPlugin("ugevr.powerwash.loader-probe", "UGEVR PowerWash Loader Probe", "1.0.0")]
    [BepInProcess(PowerWashIdentity.Executable)]
    public sealed class PowerWashLoaderProbe : BasePlugin
    {
        static int attempted;

        public override void Load()
        {
            try
            {
                string nonce = PowerWashIdentity.ReadProbeNonce(Environment.GetCommandLineArgs());
                if (nonce == null || Interlocked.Exchange(ref attempted, 1) != 0) return;
                if (!Environment.Is64BitProcess || !new Version(2020, 3, 48).Equals(Preloader.UnityVersion))
                    throw new InvalidDataException("Unexpected PowerWash preloader architecture or Unity version.");
                using (var process = Process.GetCurrentProcess())
                {
                    PowerWashIdentity.RequireStagedImage(process.MainModule.FileName);
                    Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                        "UGEVR_POWERWASH_CHAINLOADER nonce={0} pid={1} createdUtcTicks={2} preloaderUnity={3}",
                        nonce, process.Id, process.StartTime.ToUniversalTime().Ticks, Preloader.UnityVersion));
                }
            }
            catch (Exception error) when (error is ArgumentException || error is IOException ||
                error is UnauthorizedAccessException || error is Win32Exception || error is CryptographicException)
            {
                Log.LogWarning("UGEVR_POWERWASH_CHAINLOADER refused " + error.Message);
            }
        }
    }
}
