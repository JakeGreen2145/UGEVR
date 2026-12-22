using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Ugevr
{
    public enum AuthoringRendererMode { None, Hidden, NoShadowCasting }

    public enum AuthoringRendererResult
    {
        Rendered, Disabled, InvalidSelection, UnsupportedRenderer, Overlap, WouldRevealRenderer,
        InvalidSlot, UnavailableMaterial, StaleMaterialApproval
    }

    public sealed class AuthoringRendererRestorationException : Exception
    {
        public readonly Exception Operation;
        public readonly Exception Restoration;

        internal AuthoringRendererRestorationException(Exception operation, Exception restoration)
            : base("Selected renderer state was not restored. Stop using this render scope.", operation ?? restoration)
        {
            Operation = operation;
            Restoration = restoration;
        }
    }

    // The caller owns a synchronous, render-only callback on the browser's Unity thread.
    public sealed class AuthoringRendererScope
    {
        // Older Unity players have no forceRenderingOff property. Never substitute
        // Renderer.enabled, which would change the component lifecycle.
        static class Visibility
        {
            internal static readonly Func<Renderer, bool> Read;
            internal static readonly Action<Renderer, bool> Write;

            static Visibility()
            {
                var property = typeof(Renderer).GetProperty("forceRenderingOff");
                if (property == null || property.PropertyType != typeof(bool)) return;
                var get = property.GetGetMethod();
                var set = property.GetSetMethod();
                if (get == null || set == null || get.IsStatic || set.IsStatic) return;
                Read = (Func<Renderer, bool>)Delegate.CreateDelegate(typeof(Func<Renderer, bool>), get, false);
                Write = (Action<Renderer, bool>)Delegate.CreateDelegate(typeof(Action<Renderer, bool>), set, false);
            }
        }

        readonly AuthoringRendererBorrow borrow;
        readonly AuthoringRendererMode mode;

        public AuthoringRendererScope(AuthoringHandle selected, AuthoringRendererMode mode = AuthoringRendererMode.None)
        {
            if (mode < AuthoringRendererMode.None || mode > AuthoringRendererMode.NoShadowCasting)
                throw new ArgumentOutOfRangeException("mode");
            borrow = new AuthoringRendererBorrow(selected, mode != AuthoringRendererMode.None);
            this.mode = mode;
        }

        // Results other than Rendered mean the callback was not invoked.
        public AuthoringRendererResult Render(AuthoringBrowser browser, GameObject[] approvedRoots,
            AuthoringHandle approvedRenderer, Action draw)
        {
            if (draw == null) throw new ArgumentNullException("draw");
            return borrow.Run(browser, approvedRoots, approvedRenderer, renderer =>
            {
                if (mode == AuthoringRendererMode.Hidden)
                {
                    if (Visibility.Read == null || Visibility.Write == null)
                        return AuthoringRendererResult.UnsupportedRenderer;
                    return AuthoringRendererBorrow.Draw(renderer, () => Visibility.Read(renderer),
                        value => Visibility.Write(renderer, value), Visibility.Read(renderer), true, draw);
                }

                var original = renderer.shadowCastingMode;
                if (original == ShadowCastingMode.ShadowsOnly)
                    return AuthoringRendererResult.WouldRevealRenderer;
                return AuthoringRendererBorrow.Draw(renderer, () => renderer.shadowCastingMode,
                    value => renderer.shadowCastingMode = value, original, ShadowCastingMode.Off, draw);
            });
        }
    }

    internal sealed class AuthoringRendererBorrow
    {
        // The same Unity renderer cannot be borrowed by two visual scope instances.
        static readonly HashSet<Renderer> borrowed = new HashSet<Renderer>();
        readonly AuthoringHandle selected;
        readonly AuthoringSelector objectPath;
        readonly bool enabled;
        bool retired;

        internal AuthoringRendererBorrow(AuthoringHandle selected, bool enabled)
        {
            if (selected == null) throw new ArgumentNullException("selected");
            this.selected = selected;
            this.enabled = enabled;
            objectPath = new AuthoringSelector(selected.Selector.SceneName, selected.Selector.Path);
        }

        internal AuthoringRendererResult Run(AuthoringBrowser browser, GameObject[] approvedRoots,
            AuthoringHandle approvedRenderer, Func<Renderer, AuthoringRendererResult> render)
        {
            if (!enabled || retired) return AuthoringRendererResult.Disabled;
            if (browser == null || !ReferenceEquals(selected, approvedRenderer) ||
                browser.Validate(approvedRoots, selected) != AuthoringStatus.Unique)
                return AuthoringRendererResult.InvalidSelection;
            AuthoringHandle obj;
            if (browser.Resolve(approvedRoots, objectPath, out obj) != AuthoringStatus.Unique)
                return AuthoringRendererResult.InvalidSelection;

            var renderer = selected.Target as Renderer;
            if (renderer == null || (renderer.GetType() != typeof(MeshRenderer) &&
                                    renderer.GetType() != typeof(SkinnedMeshRenderer)))
                return AuthoringRendererResult.UnsupportedRenderer;

            lock (borrowed)
                if (!borrowed.Add(renderer)) return AuthoringRendererResult.Overlap;
            try
            {
                return render(renderer);
            }
            catch
            {
                retired = true;
                throw;
            }
            finally
            {
                lock (borrowed) borrowed.Remove(renderer);
            }
        }

        internal static AuthoringRendererResult Draw<T>(Renderer renderer, Func<T> read, Action<T> write,
            T original, T requested, Action draw)
        {
            var equals = EqualityComparer<T>.Default;
            if (equals.Equals(original, requested))
            {
                draw();
                return AuthoringRendererResult.Rendered;
            }

            Exception operation = null;
            try
            {
                write(requested);
                if (!equals.Equals(read(), requested))
                    throw new InvalidOperationException("Selected renderer rejected the scoped value.");
                draw();
            }
            catch (Exception error)
            {
                operation = error;
                throw;
            }
            finally
            {
                try
                {
                    // Restore this exact component. Never resolve a replacement or write over another owner.
                    if (renderer == null) throw new InvalidOperationException("Selected renderer was destroyed.");
                    T current = read();
                    if (!equals.Equals(current, original))
                    {
                        if (!equals.Equals(current, requested))
                            throw new InvalidOperationException("Selected renderer changed during the draw.");
                        write(original);
                        if (!equals.Equals(read(), original))
                            throw new InvalidOperationException("Selected renderer rejected restoration.");
                    }
                }
                catch (Exception error)
                {
                    throw new AuthoringRendererRestorationException(operation, error);
                }
            }
            return AuthoringRendererResult.Rendered;
        }
    }
}
