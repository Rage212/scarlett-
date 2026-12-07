using System;
using System.Collections.Generic;

namespace Scarlett.Models
{
    /// <summary>A game you can get from a store (Game Pass catalog or owned-but-not-installed).</summary>
    public sealed class StoreItem
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public GameSource Source { get; set; }
        public string? CoverUrl { get; set; }
        public string? HeroUrl { get; set; }
        /// <summary>URI that opens the store's install/download page for this game.</summary>
        public string InstallUri { get; set; } = "";
        /// <summary>Wide (roughly 16:9) art for store shelves.</summary>
        public string? WideUrl { get; set; }
        public string? Price { get; set; }
        public decimal? PriceAmount { get; set; }
        public bool IncludedWithGamePass { get; set; }
        public string? OriginalPrice { get; set; }
        public string? Description { get; set; }
        /// <summary>Where to buy it (opens the store at checkout).</summary>
        public string? CheckoutUri { get; set; }
        /// <summary>Genres (e.g. "Shooter", "Role playing"), where the store provides them.</summary>
        public List<string>? Categories { get; set; }
        public DateOnly? ReleaseDate { get; set; }
    }
}
