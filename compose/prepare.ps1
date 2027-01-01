# Runs inside the Compose project, against its own Dependency-Track. It can run again at any time
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$PSNativeCommandUseErrorActionPreference = $true
$server = 'http://dependency-track:8080/api/v1'
$adminFile = '/keys/dependency-track-admin.txt'
$preparedFile = '/prepared/done'
$pluginTeam = 'Vardhall plugin'
$settingsTeam = 'Vardhall settings'

function New-Secret { [Convert]::ToHexStringLower([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) }

function Connect-Administrator([string] $password) {
    Invoke-RestMethod "$server/user/login" -Method Post -Body @{ username = 'admin'; password = $password }
}

function Get-Team([string] $name) {
    Invoke-RestMethod "$server/team?pageSize=100" -Headers $headers | ForEach-Object { $_ } | Where-Object name -EQ $name
}

function Remove-Team([string] $name) {
    foreach ($team in @(Get-Team $name)) {
        Invoke-RestMethod "$server/team" -Method Delete -Headers $headers -ContentType 'application/json' -Body (@{ uuid = $team.uuid; name = $team.name } | ConvertTo-Json) | Out-Null
    }
}

function Add-Permission($team, [string[]] $permissions) {
    foreach ($permission in $permissions) {
        Invoke-RestMethod "$server/permission/$permission/team/$($team.uuid)" -Method Post -Headers $headers -ContentType 'application/json' | Out-Null
    }
}

function New-TeamKey([string] $name, [string[]] $permissions) {
    # Nobody can read an old key again
    Remove-Team $name
    $team = Invoke-RestMethod "$server/team" -Method Put -Headers $headers -ContentType 'application/json' -Body (@{ name = $name } | ConvertTo-Json)
    Add-Permission $team $permissions
    (Invoke-RestMethod "$server/team/$($team.uuid)/key" -Method Put -Headers $headers).key
}

# online.yaml does not start without this file. It is in a volume, so it is gone when the data is
Remove-Item $preparedFile -ErrorAction Ignore

if (-not (Test-Path $adminFile)) {
    # First the file, or a stop between the steps would lose the password. The next run goes on with the same one
    if (-not (Test-Path "$adminFile.new")) {
        Set-Content "$adminFile.part" (New-Secret) -NoNewline
        Move-Item "$adminFile.part" "$adminFile.new" -Force
    }

    $password = Get-Content "$adminFile.new" -Raw
    try {
        Connect-Administrator $password | Out-Null
    }
    catch {
        Invoke-RestMethod "$server/user/forceChangePassword" -Method Post -Body @{ username = 'admin'; password = 'admin'; newPassword = $password; confirmPassword = $password } | Out-Null
    }

    Move-Item "$adminFile.new" $adminFile
}

try {
    $headers = @{ Authorization = "Bearer $(Connect-Administrator (Get-Content $adminFile -Raw))" }
}
catch {
    throw "Dependency-Track does not accept the password in the folder ""keys"". When its data was deleted, delete that folder too, and start again. $_"
}

$env:VARDHALL_DEPENDENCY_TRACK_KEY = New-TeamKey $settingsTeam 'SYSTEM_CONFIGURATION_READ', 'SYSTEM_CONFIGURATION_UPDATE', 'POLICY_MANAGEMENT_READ', 'POLICY_MANAGEMENT_CREATE', 'POLICY_MANAGEMENT_UPDATE'
try {
    vardhall configure --settings /compose/dependency-track.json --dependency-track http://dependency-track:8080
}
finally {
    Remove-Team $settingsTeam
}

$pluginPermissions = 'VIEW_PORTFOLIO', 'VIEW_VULNERABILITY', 'VIEW_POLICY_VIOLATION', 'SYSTEM_CONFIGURATION_READ', 'BOM_UPLOAD', 'PROJECT_CREATION_UPLOAD', 'PORTFOLIO_MANAGEMENT_UPDATE'
if (Test-Path /keys/dependency-track.env) {
    # An update can need more than the version that made the key
    foreach ($team in @(Get-Team $pluginTeam)) {
        Add-Permission $team ($pluginPermissions | Where-Object { $_ -notin $team.permissions.name })
    }
}
else {
    $key = New-TeamKey $pluginTeam $pluginPermissions
    Set-Content /keys/dependency-track.env "VARDHALL_DEPENDENCY_TRACK_KEY=$key"
}

if (-not (Test-Path /keys/plugins.env)) {
    Set-Content /keys/plugins.env "VARDHALL_PLUGIN_KEY=$(New-Secret)"
}

# The hub writes the password of its first administrator here, with an account of its own
New-Item /keys/first -ItemType Directory -Force | Out-Null
chown 1654 /keys/first

# This container is root. The other files belong to whoever has the source, and nobody else reads them
$files = @(Get-ChildItem /keys -File | ForEach-Object FullName)
chown --reference=/compose/prepare.ps1 /keys @files
chmod 600 @files

Set-Content $preparedFile 'Dependency-Track has the settings of Vardhall.'

'Dependency-Track is ready, and the keys are in the folder "keys".'
