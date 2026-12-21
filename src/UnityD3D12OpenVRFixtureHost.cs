using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Scheduler = Ugevr.UnityD3D12Scheduler;

namespace Ugevr
{
    // Fixture ingress for a state-tracked stereo producer. Neither D3D12 state
    // nor compositor read completion is inferred from a Unity texture pointer.
    internal static class UnityD3D12OpenVRFixtureHost
    {
        static readonly HashSet<IntPtr> ownedTextures = new HashSet<IntPtr>();

        [DllImport("UgevrUnityD3D12.dll", ExactSpelling = true)]
        static extern IntPtr UgevrD3D12TextureIdentity(ulong generation, IntPtr texture);

        internal static bool Queue(Scheduler.Frame frame, IntPtr compositor,
            Scheduler.Texture left, Scheduler.Texture right, Scheduler.Texture first, Scheduler.Texture second,
            Func<IDisposable> retainTextures, Func<IntPtr> currentCompositor,
            Func<IntPtr, bool> callbackJoined, Func<Scheduler.Frame, bool> compositorRetired)
        {
            Scheduler.RequireIssuer();
            if (frame.Generation == 0 || frame.Number == 0 || frame.Revision == 0 || compositor == IntPtr.Zero ||
                retainTextures == null || currentCompositor == null || callbackJoined == null || compositorRetired == null)
                throw new ArgumentException("Fixture ingress requires an explicit frame, runtime and custody proofs.");
            var binding = UnityD3D12OpenVROwner.UgevrD3D12OpenVRBinding(frame.Generation);
            if (binding.Device == IntPtr.Zero || binding.Queue == IntPtr.Zero) return false;

            var identities = new HashSet<IntPtr>();
            foreach (var texture in new[] { left, right, first, second })
            {
                var identity = UgevrD3D12TextureIdentity(frame.Generation, texture.Pointer);
                if (identity == IntPtr.Zero || !identities.Add(identity) || ownedTextures.Contains(identity))
                    return false;
            }

            // Reserve the entire quartet before running the resource factory,
            // including against synchronous reentry and overlapping subsets.
            ownedTextures.UnionWith(identities);
            IDisposable retained;
            try
            {
                retained = retainTextures();
                if (retained == null) throw new InvalidOperationException("Missing fixture texture custody.");
            }
            catch
            {
                ownedTextures.ExceptWith(identities);
                throw;
            }

            var custody = Scheduler.Resources.Claim(retained);
            if (custody == null)
            {
                ownedTextures.ExceptWith(identities);
                return false;
            }
            var claim = new TextureClaim(identities, custody);
            var lineage = new List<IntPtr>();
            UnityD3D12OpenVROwner owner;
            try
            {
                owner = new UnityD3D12OpenVROwner(frame, binding, compositor, claim, currentCompositor,
                    latest => Joined(lineage, latest, callbackJoined), compositorRetired, lineage.Add);
            }
            catch
            {
                claim.Dispose();
                throw;
            }
            using (owner) return owner.Queue(left, right, first, second);
        }

        static bool Joined(List<IntPtr> lineage, IntPtr latest, Func<IntPtr, bool> verify)
        {
            if (lineage.Count == 0 || lineage[lineage.Count - 1] != latest) return false;
            foreach (var token in lineage)
                if (!verify(token)) return false;
            return true;
        }

        sealed class TextureClaim : IDisposable
        {
            readonly HashSet<IntPtr> identities;
            readonly Scheduler.Resources textures;

            internal TextureClaim(HashSet<IntPtr> identities, Scheduler.Resources textures)
            {
                this.identities = identities;
                this.textures = textures;
            }

            public void Dispose()
            {
                Scheduler.RequireIssuer();
                // Leave the identities reserved if release is uncertain.
                textures.Dispose();
                ownedTextures.ExceptWith(identities);
            }
        }
    }
}
