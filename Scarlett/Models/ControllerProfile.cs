using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Scarlett.Models
{
    internal sealed record ControllerProfile(int Version, Dictionary<GamepadInputId, int> Keyboard,
        Dictionary<GamepadInputId, GamepadInputId> Controller, int? LeftTrigger, int? RightTrigger)
    {
        internal const int MaximumFileSize = 32768;

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = true,
            MaxDepth = 5,
            Converters = { new JsonStringEnumConverter<GamepadInputId>(allowIntegerValues: false) },
        };

        internal string Export() => JsonSerializer.Serialize(this, Options);

        internal static ControllerProfile? Parse(string json)
        {
            if (json.Length > MaximumFileSize) return null;
            try
            {
                var profile = JsonSerializer.Deserialize<ControllerProfile>(json, Options);
                if (profile is not { Version: 1, Keyboard: { }, Controller: { } } ||
                    profile.Keyboard.Any(pair => !ValidInput(pair.Key) || pair.Value is < 0 or > 254) ||
                    profile.Controller.Any(pair => !ValidInput(pair.Key) || !Enum.IsDefined(pair.Value)) ||
                    profile.LeftTrigger.HasValue != profile.RightTrigger.HasValue ||
                    profile.LeftTrigger is < 0 or > 100 || profile.RightTrigger is < 0 or > 100)
                    return null;
                return profile;
            }
            catch (JsonException) { return null; }
        }

        private static bool ValidInput(GamepadInputId id) => Enum.IsDefined(id) && id != GamepadInputId.Nothing;
    }
}
