using System;
using System.Linq;
using System.Text.Json;

namespace Scarlett.Services
{
    internal sealed record OverlayPlugin(string Id, Version Version, string Name, string Description, string Permission, string Json)
    {
        internal string Category => Permission switch
        {
            "battery.read" => "System",
            "lossless-scaling.open" => "Graphics",
            _ => "General",
        };

        internal bool Matches(string query) =>
            Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            Description.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            Category.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            Id.Contains(query, StringComparison.OrdinalIgnoreCase);

        internal static OverlayPlugin? Parse(JsonElement item)
        {
            if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Count() != 6 ||
                !item.TryGetProperty("api", out var api) || api.ValueKind != JsonValueKind.Number ||
                !api.TryGetInt32(out int number) || number != 1) return null;

            string? Read(string key, int max) => item.TryGetProperty(key, out var field) &&
                field.ValueKind == JsonValueKind.String && field.GetString() is { } value &&
                value.Length > 0 && value.Length <= max && !value.Any(char.IsControl) ? value : null;
            string? id = Read("id", 48);
            string? name = Read("name", 64);
            string? description = Read("description", 240);
            string? permission = Read("permission", 24);
            if (id == null || id.Any(c => !(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-')) ||
                name == null || description == null || permission is not ("none" or "battery.read" or "lossless-scaling.open") ||
                !System.Version.TryParse(Read("version", 24), out var version) || version.Build < 0 || version.Revision >= 0)
                return null;
            return new(id, version, name, description, permission, item.GetRawText());
        }
    }
}
