#!/bin/bash
# Follows Scarlett's log on the Ally and shows download mode's power lines as they are written:
# the limit in force, processor watts, battery draw, download speed (one line every 15 s while dark),
# plus the panel switch and the sleep flow around them. Read-only. Stop with Ctrl+C.
#
#   scripts/experiments/watch-dark-power.sh          follow from now
#   scripts/experiments/watch-dark-power.sh 200      also show matches from the last 200 log lines first
#
# To try another limit: put a whole number from 3 to 7 in the file dev-dark-watts in Scarlett's LocalState
# folder on the Ally (it is read each time download mode goes dark; delete it to go back to the default 5 W):
#   ssh ally 'Set-Content "$env:LOCALAPPDATA\Packages\Scarlett_yzt3y8c8yzts0\LocalState\dev-dark-watts" 4'
#   ssh ally 'Remove-Item "$env:LOCALAPPDATA\Packages\Scarlett_yzt3y8c8yzts0\LocalState\dev-dark-watts"'
tail="${1:-0}"
# The log is UTF-8 (→, ·, –): read and print it as such. The firmware writes repeated every 6 s are left out;
# the "[Sleep] power: asked N W ... accepted" line says what the firmware answered.
ssh ally "[Console]::OutputEncoding = [Text.Encoding]::UTF8; Get-Content \"\$env:LOCALAPPDATA\\Packages\\Scarlett_yzt3y8c8yzts0\\LocalCache\\Local\\Scarlett\\LaunchTrace.log\" -Encoding UTF8 -Wait -Tail $tail | Where-Object { \$_ -match '\\[Sleep\\]|\\[Power\\] override|\\[Downloads\\]' }"
