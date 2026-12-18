using System.IO;

namespace Ugevr
{
    // This token belongs to one eye pair. Only successful pairs attempt consumption.
    public struct CaptureRequestAdmission
    {
        readonly bool canConsume;
        public readonly bool CaptureNativeUiState, CaptureBeforeUi;
        CaptureRequestAdmission(bool eligible,bool nativeUi,bool beforeUi)
        {canConsume=eligible;CaptureNativeUiState=nativeUi;CaptureBeforeUi=beforeUi;}

        public static CaptureRequestAdmission BeforePair(bool nativeUiEnabled,bool imagesEnabled,bool overlayEnabled,string requestPath,bool beforeUi=false)
        {
            bool early=overlayEnabled && (nativeUiEnabled || beforeUi);
            bool eligible=imagesEnabled && (!early || File.Exists(requestPath));
            return new CaptureRequestAdmission(eligible,eligible && early && nativeUiEnabled,eligible && early && beforeUi);
        }
        public bool TryConsume(string requestPath)
        {
            if(!canConsume || !File.Exists(requestPath)) return false;
            File.Delete(requestPath);
            return true;
        }
    }
}
