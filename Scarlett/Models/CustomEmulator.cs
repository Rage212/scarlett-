namespace Scarlett.Models
{
    /// <summary>An emulator you added yourself, beyond the ones Scarlett knows (see Emulators and HandAdded).</summary>
    public sealed class CustomEmulator
    {
        /// <summary>"custom-mesen": what its games remember in <see cref="Game.Emulator"/>.</summary>
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        /// <summary>The emulator's program.</summary>
        public string Exe { get; set; } = "";
        /// <summary>What it is started with; {rom} stands for the game's file.</summary>
        public string Arguments { get; set; } = "{rom}";
    }
}
