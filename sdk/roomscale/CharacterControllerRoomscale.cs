using System;
using System.Collections.Generic;
using UnityEngine;
using Ugevr;

namespace Ugevr.Roomscale
{
    // Author-owned Unity thread binding. The local movement owner must serialize
    // its other movement outside Step, including in collision callbacks.
    public sealed class CharacterControllerRoomscale : IDisposable
    {
        static readonly HashSet<int> BoundControllers = new HashSet<int>();
        readonly CharacterController controller;
        readonly int controllerId;
        readonly HorizontalRoomscale motion = new HorizontalRoomscale();
        bool stepping, disposed;

        public CharacterControllerRoomscale(CharacterController localController)
        {
            if (!localController) throw new ArgumentNullException(nameof(localController));
            controllerId = localController.GetInstanceID();
            if (!BoundControllers.Add(controllerId))
                throw new InvalidOperationException("The local controller already has a roomscale owner.");
            controller = localController;
        }

        public PhaseResult Step(ulong phase, Position? trackedHead, Orientation uprightViewBasis,
            double unitsPerMeter, Transition transition)
        {
            if (disposed) throw new ObjectDisposedException(nameof(CharacterControllerRoomscale));
            if (stepping) throw new InvalidOperationException("Roomscale movement is already in progress.");
            if (!controller) throw new InvalidOperationException("Rebind roomscale to the replacement local controller.");
            if (!controller.enabled || !controller.gameObject.activeInHierarchy) trackedHead = null;

            stepping = true;
            try
            {
                return motion.Step(phase, trackedHead, uprightViewBasis, unitsPerMeter, transition, Sweep);
            }
            catch
            {
                // A failed Unity call may already have moved the body. Retire this
                // binding so a subsequent phase cannot guess at reconciliation.
                DisposeBinding();
                throw;
            }
            finally { stepping = false; }
        }

        Position Sweep(Position request)
        {
            var delta = new Vector3((float)request.X, 0, (float)request.Z);
            if (float.IsNaN(delta.x) || float.IsNaN(delta.z)
                || float.IsInfinity(delta.x) || float.IsInfinity(delta.z))
                throw new ArgumentOutOfRangeException(nameof(request));
            Transform body = controller.transform;
            Vector3 before = body.position;
            controller.Move(delta);
            Vector3 accepted = body.position - before;
            return new Position(accepted.x, accepted.y, accepted.z);
        }

        public void Dispose()
        {
            if (stepping) throw new InvalidOperationException("Cannot release roomscale during movement.");
            DisposeBinding();
        }

        void DisposeBinding()
        {
            if (disposed) return;
            disposed = true;
            BoundControllers.Remove(controllerId);
        }
    }
}
