# Builds both game versions and copies the runtime files to the local RimWorld Mods folder.
# Replaces the deployed copies of these folders; the DevTests launcher refuses to run until the install matches the working tree.
# -Skip16 leaves the 1.6 build as it is: the installed game is 1.7, so an art or animation loop can skip it. Build 1.6 before a ticket round ends.
param([switch]$Skip16)
$ErrorActionPreference = "Stop"

# A git worktree lives outside the workspace, so RIMWORLD_SHARED_ROOT can point at the workspace's _Shared folder.
$sharedRoot = if ($env:RIMWORLD_SHARED_ROOT) { $env:RIMWORLD_SHARED_ROOT } else { Join-Path $PSScriptRoot "..\_Shared" }
. (Join-Path $sharedRoot "RimWorldModTools.ps1")

$project = Join-Path $PSScriptRoot "Source\Spearfishing.csproj"

# Claim the shared RimWorld install for this checkout first, so this deploy cannot overwrite a tree another checkout is testing.
python (Join-Path $PSScriptRoot "tools\spear_test.py") lease take --purpose deploy
if ($LASTEXITCODE -ne 0) { throw "Another checkout holds the RimWorld install; see the message above, or run: python tools/spear_test.py status" }
if (-not $Skip16) {
    Invoke-RimWorldDotNetBuild -ProjectPath $project -BuildArguments @('/p:UseSharedCompilation=false', '/p:RimWorldVersion=1.6')
}

# Keep this list equal to DevTests/devtests.json runtimeFolders.
$folders = @("About", "1.6", "1.7", "Defs", "Patches", "Languages", "Textures", "Mods") |
    Where-Object { Test-Path -LiteralPath (Join-Path $PSScriptRoot $_) }

Invoke-RimWorldModDeploy `
    -ModName "Spearfishing" `
    -SourceRoot $PSScriptRoot `
    -BuildPath $project `
    -Configuration "Release" `
    -Folders $folders `
    -Files @("LoadFolders.xml") `
    -RemoveFilePatterns @("*.pdb")
