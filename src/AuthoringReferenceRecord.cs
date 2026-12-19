#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace Ugevr
{
    // Portable record for one supported member: MeshRenderer.probeAnchor = Transform.
    public sealed class AuthoringReferenceRecord
    {
        public const string Kind = "mesh_probe_anchor";
        public readonly string Game, Build;
        public readonly long Revision;
        public readonly AuthoringSelector Renderer, Anchor;
        public bool Removed { get { return Renderer == null; } }

        AuthoringReferenceRecord(string game, string build, long revision,
            AuthoringSelector renderer, AuthoringSelector anchor)
        {
            Game = game;
            Build = build;
            Revision = revision;
            Renderer = renderer;
            Anchor = anchor;
        }

        public static AuthoringReferenceRecord Read(IDictionary<string, string> fields)
        {
            if (fields == null || Get(fields, "schema_version") != "1" || Get(fields, "kind") != Kind)
                throw new FormatException("Unsupported authoring reference schema or kind.");
            string game = Get(fields, "game_id");
            string build = Get(fields, "build_sha256");
            if (game.Length == 0 || game.Length > 64 || !IsBuildHash(build))
                throw new FormatException("Invalid authoring reference identity.");
            long revision = ReadRevision(Get(fields, "revision"));
            string removed;
            if (fields.TryGetValue("removed", out removed))
            {
                if (removed != "true" || fields.Count != 6 || revision == 0)
                    throw new FormatException("Invalid authoring reference removal marker.");
                return new AuthoringReferenceRecord(game, build, revision, null, null);
            }
            var renderer = ReadSelector(fields, "renderer");
            var anchor = ReadSelector(fields, "anchor");
            if (fields.Count != 8 + renderer.Path.Length + anchor.Path.Length)
                throw new FormatException("Unexpected authoring reference fields.");
            return new AuthoringReferenceRecord(game, build, revision, renderer, anchor);
        }

        internal bool Matches(AuthoringReferenceRecord other)
        {
            return other != null && !Removed && !other.Removed && Game == other.Game && Build == other.Build &&
                Revision == other.Revision && Renderer.Matches(other.Renderer) && Anchor.Matches(other.Anchor);
        }

        internal static long ReadRevision(string value)
        {
            long revision;
            if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out revision) ||
                value != revision.ToString(CultureInfo.InvariantCulture))
                throw new FormatException("Invalid authoring reference revision.");
            return revision;
        }

        internal static bool IsBuildHash(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
                if ((c < '0' || c > '9') && (c < 'a' || c > 'f')) return false;
            return true;
        }

        static AuthoringSelector ReadSelector(IDictionary<string, string> fields, string prefix)
        {
            string text = Get(fields, prefix + "_path_count");
            int count;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out count) ||
                count < 1 || count > AuthoringSelector.MaxDepth || text != count.ToString(CultureInfo.InvariantCulture))
                throw new FormatException("Invalid authoring reference path count.");
            var path = new string[count];
            for (int i = 0; i < path.Length; i++)
                path[i] = Get(fields, prefix + "_path_" + i.ToString(CultureInfo.InvariantCulture));
            return new AuthoringSelector(Get(fields, "scene_name"), path);
        }

        static string Get(IDictionary<string, string> fields, string key)
        {
            string value;
            if (!fields.TryGetValue(key, out value) || value == null)
                throw new FormatException("Missing authoring reference field: " + key);
            return value;
        }
    }
}
