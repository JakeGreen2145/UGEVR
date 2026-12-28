using System;
using UnityEngine;
using UnityEngine.Rendering;
using Scheduler = Ugevr.UnityD3D12Scheduler;

namespace Ugevr
{
    // The producer must know both states at the point of issue. Native
    // recording restores them before returning the list to Unity.
    internal sealed class D3D12SpatialUpscalerBridge : ISpatialUpscaler, IDisposable
    {
        const uint UnityStateTrackedFlag = 4u;
        readonly Scheduler.State sourceState, destinationState;
        readonly bool useUnityStateTracker;
        CommandBuffer commands;
        bool closed;

        internal D3D12SpatialUpscalerBridge()
            : this(Scheduler.State.PixelShaderResource, Scheduler.State.RenderTarget, true) { }

        internal D3D12SpatialUpscalerBridge(Scheduler.State source, Scheduler.State destination)
            : this(source, destination, false) { }

        D3D12SpatialUpscalerBridge(Scheduler.State source, Scheduler.State destination, bool trackUnityStates)
        {
            sourceState = source;
            destinationState = destination;
            useUnityStateTracker = trackUnityStates;
        }

        public bool IsAvailable
        {
            get { return !closed && Scheduler.CasIsAvailable(); }
        }

        static uint Flags(RenderTexture source, RenderTexture destination)
        {
            return (source.sRGB ? 1u : 0u) | (destination.sRGB ? 2u : 0u);
        }

        public bool TryUpscalePair(RenderTexture leftSource, RenderTexture rightSource,
            RenderTexture leftDestination, RenderTexture rightDestination, float sharpness)
        {
            if (!IsAvailable || !leftSource || !rightSource || !leftDestination || !rightDestination)
                return false;
            try
            {
                if (!leftSource.IsCreated() || !rightSource.IsCreated() ||
                    !leftDestination.IsCreated() || !rightDestination.IsCreated()) return false;
                var pair = new Scheduler.Stereo {
                    Left = new Scheduler.Texture(leftSource.GetNativeTexturePtr(), sourceState),
                    Right = new Scheduler.Texture(rightSource.GetNativeTexturePtr(), sourceState),
                    Target = new Scheduler.Texture(leftDestination.GetNativeTexturePtr(), destinationState),
                    SecondTarget = new Scheduler.Texture(rightDestination.GetNativeTexturePtr(), destinationState)
                };
                if (commands == null) commands = new CommandBuffer();
                uint leftFlags = Flags(leftSource, leftDestination) | (useUnityStateTracker ? UnityStateTrackedFlag : 0u);
                return Scheduler.CasQueuePair(commands, ref pair, sharpness,
                    leftFlags, Flags(rightSource, rightDestination));
            }
            catch (Exception)
            {
                closed = true;
                return false;
            }
        }

        public void Dispose()
        {
            closed = true;
            if (commands != null) commands.Dispose();
            commands = null;
        }
    }
}
