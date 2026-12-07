namespace Scarlett.Services.Power
{
    /// <summary>
    /// The PowerShell that <see cref="ArmouryCrateServices"/> runs as administrator to switch Armoury Crate off or back
    /// on. Kept apart from the code that runs it so the script can be checked without an Ally. Its services are switched
    /// with <see cref="ServiceScripts"/>, which never waits on their cooperation: Armoury Crate's service can leave a stop
    /// request unanswered for minutes.
    /// </summary>
    internal static class ArmouryCrateScripts
    {
        // The services that apply Armoury Crate's operating modes and power limits, and the programs that go with them.
        internal static readonly string[] Services = { "ArmouryCrateSEService", "ArmouryCrateControlInterface" };
        internal static readonly string[] Processes = { "ArmouryCrateSE", "ArmouryCrateSE.Service", "ArmouryCrateSE.UserSessionHelper" };

        internal const int StopGraceSeconds = ServiceScripts.StopGraceSeconds, EndSeconds = ServiceScripts.EndSeconds;
        internal const int StartSeconds = ServiceScripts.StartSeconds;

        /// <param name="enabled">Armoury Crate's services on (it gets the device) or off.</param>
        /// <param name="slotScript">Puts Scarlett's widget in Game Bar's device slot, or what was there before back.</param>
        /// <param name="others">What switches the third-party apps off, or the one that gets the device on
        /// (<see cref="ControlSoftware"/>). Runs after Armoury Crate's own change, inside the same rollback.</param>
        internal static string ChangeScript(bool enabled, string slotScript, string others = "") => $$"""
            $ErrorActionPreference = 'Stop'
            {{ServiceScripts.Setup(Services, Processes)}}
            $enable = {{(enabled ? "$true" : "$false")}}
            try {
                Step '{{(enabled ? "maker-on" : "maker-off")}}'
                if ($enable) {
                    {{ServiceScripts.Start("Armoury Crate did not start")}}
                } else {
                    {{ServiceScripts.Stop}}
                }
                {{others}}
                Step 'widget'
                {{slotScript}}
            } catch {
                {{ServiceScripts.Rollback}}
                exit 1
            }
            # Game Bar may be closed already. Its refresh can't change the result of the handoff.
            Get-Process -Name GameBar -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            exit 0
            """;
    }
}
