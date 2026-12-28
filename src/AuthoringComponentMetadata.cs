using System;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace Ugevr
{
    public sealed partial class AuthoringBrowser
    {
        public const int MaxExportedComponentFields = 64;
        public const int MaxComponentMetadataText = 128 * 1024;

        static FieldInfo[] DeclaredFields(Component component)
        {
            return component.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
        }

        // Flow-style YAML with JSON arrays. Export declarations only, without reading field values.
        public AuthoringStatus ExportComponentFields(GameObject[] approvedRoots, AuthoringHandle selected,
                                                     bool explicitlyEnabled, out string yaml)
        {
            yaml = null;
            if (!explicitlyEnabled) return AuthoringStatus.Disabled;
            var status = Validate(approvedRoots, selected);
            if (status != AuthoringStatus.Unique) return status;
            var component = selected.Target as Component;
            if (ReferenceEquals(component, null)) return AuthoringStatus.UnsupportedComponent;

            GameObject owner;
            status = ValidateComponentOwner(approvedRoots, selected, component, out owner);
            if (status != AuthoringStatus.Unique) return status;
            try
            {
                var fields = DeclaredFields(component);
                if (fields.Length > MaxExportedComponentFields) return AuthoringStatus.LimitExceeded;
                var rows = new string[fields.Length];
                for (int i = 0; i < fields.Length; ++i)
                {
                    string name = fields[i].Name;
                    string type = fields[i].FieldType.AssemblyQualifiedName;
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(type)) return AuthoringStatus.Unavailable;
                    if (name.Length > MaxText || type.Length > MaxText) return AuthoringStatus.LimitExceeded;
                    var row = new StringBuilder("[");
                    Quote(row, name);
                    row.Append(',');
                    Quote(row, type);
                    rows[i] = row.Append(']').ToString();
                }
                Array.Sort(rows, StringComparer.Ordinal);

                var selector = selected.Selector;
                var result = new StringBuilder("[[\"ugevr-component-fields-v1\",");
                Quote(result, selector.SceneName);
                result.Append(',');
                Quote(result, selector.ComponentType);
                foreach (string segment in selector.Path)
                {
                    result.Append(',');
                    Quote(result, segment);
                }
                result.Append(']');
                foreach (string row in rows)
                {
                    if (result.Length + row.Length + 3 > MaxComponentMetadataText)
                        return AuthoringStatus.LimitExceeded;
                    result.Append(",\n").Append(row);
                }
                yaml = result.Append(']').ToString();
                return AuthoringStatus.Complete;
            }
            catch (Exception) { return AuthoringStatus.Unavailable; }
        }
    }
}
