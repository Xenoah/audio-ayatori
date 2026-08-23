[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern("^[0-9a-fA-F]{40}$")]
    [string]$Revision
)

$ErrorActionPreference = "Stop"
$upstream = Join-Path $PSScriptRoot "_upstream"
$destination = Join-Path $PSScriptRoot "ReferenceAudioCodec"

if (Test-Path $upstream) {
    throw "Already exists: $upstream"
}

if (Test-Path $destination) {
    throw "Already exists: $destination"
}

git clone --filter=blob:none --no-checkout https://github.com/microsoft/Windows-driver-samples.git $upstream
git -C $upstream sparse-checkout init --cone
git -C $upstream sparse-checkout set audio/Acx/Samples/AudioCodec audio/Acx/Samples/Common LICENSE
git -C $upstream checkout $Revision

Copy-Item -Recurse -Path (Join-Path $upstream "audio/Acx/Samples/AudioCodec") -Destination $destination
Copy-Item -Recurse -Path (Join-Path $upstream "audio/Acx/Samples/Common") -Destination (Join-Path $PSScriptRoot "ReferenceCommon")
Copy-Item -Path (Join-Path $upstream "LICENSE") -Destination (Join-Path $PSScriptRoot "MICROSOFT-SAMPLES-LICENSE")

Write-Host "Reference copied to $destination"
Write-Host "Pinned revision: $(git -C $upstream rev-parse HEAD)"
