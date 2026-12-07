using System.Text.Json.Serialization;

namespace Scarlett.Models
{
    public enum GameSource { Steam, Xbox, Epic, Gog, Manual, Emulated }

    public enum LaunchKind { Uri, Aumid, Exe }

    /// <summary>One installed game, from any store. Serialized to the library cache.</summary>
    public sealed class Game
    {
        /// <summary>Stable unique key, e.g. "steam:1030300".</summary>
        public string Key { get; set; } = "";
        public GameSource Source { get; set; }
        /// <summary>Store-specific id: Steam appid, Xbox package family name, Epic AppName, GOG id; an emulated game's ROM path.</summary>
        public string SourceId { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>The store's own name when you renamed the game (see GameNames); null when not renamed.</summary>
        public string? StoreName { get; set; }
        /// <summary>
        /// The name used to find art and store data. Store games keep their store name, so renaming only changes what's shown.
        /// Games you added yourself (emulated ones too) have no store record, so their (new) name is the best match.
        /// </summary>
        [JsonIgnore]
        public string MatchName => Source is GameSource.Manual or GameSource.Emulated ? Name : StoreName ?? Name;
        /// <summary>True for manually added apps (shown under Library → Apps instead of games).</summary>
        public bool IsApp { get; set; }
        /// <summary>Microsoft Store product id (Xbox games), used to match Game Pass entries.</summary>
        public string? StoreId { get; set; }
        public string? InstallDir { get; set; }
        /// <summary>An emulated game's system, e.g. "ps2" (see EmuPlatforms); null for everything else.</summary>
        public string? Platform { get; set; }
        /// <summary>The emulator an emulated game starts with: "dolphin", or "retroarch:snes9x" for a RetroArch core.</summary>
        public string? Emulator { get; set; }
        /// <summary>An emulated game you added yourself, with an emulator you picked: a search for emulators doesn't change it.</summary>
        public bool ByHand { get; set; }

        public LaunchKind LaunchKind { get; set; }
        public string LaunchTarget { get; set; } = "";
        public string? LaunchArgs { get; set; }
        public string? WorkingDir { get; set; }
        /// <summary>
        /// For a game or app added by hand: the program it turned out to run as, when that isn't what starts it (the
        /// game behind a launcher or a shortcut). Scarlett notes it when it starts the title and sees its window.
        /// </summary>
        public string? RunsAs { get; set; }

        /// <summary>Last played (unix seconds): the store's record or our own launch, whichever is newer.</summary>
        public long LastPlayed { get; set; }
        /// <summary>When the game was installed (unix seconds), best effort.</summary>
        public long Added { get; set; }

        /// <summary>Art the store already keeps on disk; used when SteamGridDB has nothing.</summary>
        public string? LocalCover { get; set; }
        public string? LocalLandscape { get; set; }
        public string? LocalHero { get; set; }
        public string? LocalLogo { get; set; }

        [JsonIgnore]
        public string SourceLabel => Source switch
        {
            GameSource.Steam => "Steam",
            GameSource.Xbox => "Xbox",
            GameSource.Epic => "Epic",
            GameSource.Gog => "GOG",
            GameSource.Manual => IsApp ? "App" : "Added by you",
            GameSource.Emulated => "Emulated",
            _ => Source.ToString()
        };
    }
}
