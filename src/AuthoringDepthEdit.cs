using UnityEngine;

namespace Ugevr
{
    public sealed partial class AuthoringOperations
    {
        // Require an observation of this exact handle. Preview does not read Camera.depth.
        public AuthoringOperationResult PreviewDepth(GameObject[] roots, string owner, AuthoringHandle target,
            AuthoringCameraInfo inspected, float depth, long frame)
        {
            float? baseline = null;
            if (target != null && inspected != null &&
                ReferenceEquals(target.InspectionIdentity, inspected.InspectionIdentity))
                baseline = inspected.Depth;
            return Preview(roots, new AuthoringOperation(owner, target,
                AuthoringOperationKind.SetDepth, null, frame, depth, baseline));
        }
    }
}
