#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Ugevr
{
    public sealed class AuthoringVisibilityRecord
    {
        public const string Kind = "renderer_visibility";
        public readonly string Game, Build;
        public readonly long Revision, SelectorRevision;
        public readonly AuthoringSelector Renderer;
        public bool Removed { get { return Renderer == null; } }

        AuthoringVisibilityRecord(string game, string build, long revision, long selectorRevision,
                                   AuthoringSelector renderer)
        {
            Game = game;
            Build = build;
            Revision = revision;
            SelectorRevision = selectorRevision;
            Renderer = renderer;
        }

        public static AuthoringVisibilityRecord Read(IDictionary<string, string> fields)
        {
            if (fields == null || Get(fields, "schema_version") != "1" || Get(fields, "kind") != Kind)
                throw new FormatException("Unsupported renderer visibility schema or kind.");
            string game = Get(fields, "game_id"), build = Get(fields, "build_sha256");
            long revision = AuthoringReferenceRecord.ReadRevision(Get(fields, "revision"));
            if (game.Length == 0 || game.Length > 64 || !AuthoringReferenceRecord.IsBuildHash(build) || revision == 0)
                throw new FormatException("Invalid renderer visibility identity or revision.");
            string removed;
            if (fields.TryGetValue("removed", out removed))
            {
                if (removed != "true" || fields.Count != 6) throw new FormatException("Invalid visibility removal.");
                return new AuthoringVisibilityRecord(game, build, revision, 0, null);
            }

            long selection = AuthoringReferenceRecord.ReadRevision(Get(fields, "selector_revision"));
            long count = AuthoringReferenceRecord.ReadRevision(Get(fields, "path_count"));
            string type = Get(fields, "component_type");
            if (selection == 0 || count < 1 || count > AuthoringSelector.MaxDepth ||
                fields.Count != 10 + count || Get(fields, "mode") != "hide_eye_color" ||
                !(type.StartsWith("UnityEngine.MeshRenderer, ", StringComparison.Ordinal) ||
                  type.StartsWith("UnityEngine.SkinnedMeshRenderer, ", StringComparison.Ordinal)))
                throw new FormatException("Invalid renderer visibility selection or mode.");
            var path = new string[(int)count];
            for (int i = 0; i < path.Length; i++)
                path[i] = Get(fields, "path_" + i.ToString(CultureInfo.InvariantCulture));
            return new AuthoringVisibilityRecord(game, build, revision, selection,
                new AuthoringSelector(Get(fields, "scene_name"), path, type));
        }

        internal bool Matches(AuthoringVisibilityRecord other)
        {
            return other != null && !Removed && !other.Removed && Game == other.Game && Build == other.Build &&
                Revision == other.Revision && SelectorRevision == other.SelectorRevision && Renderer.Matches(other.Renderer);
        }

        static string Get(IDictionary<string, string> fields, string key)
        {
            string value;
            if (!fields.TryGetValue(key, out value) || value == null)
                throw new FormatException("Missing renderer visibility field: " + key);
            return value;
        }
    }
}
