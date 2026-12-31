# The first visit after an installation: uses the link of "recover", looks at the pages, and makes the keys for the commands
param([Parameter(Mandatory)][string] $Hub, [Parameter(Mandatory)][string] $Link, [Parameter(Mandatory)][string] $Address)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$script:cookie = $null

# The cookie is only for HTTPS, so PowerShell would not send it by itself
function Send([string] $method, [string] $path, $body) {
    $options = @{ Method = $method; Uri = "$Hub/$path"; Headers = @{ 'X-Vardhall-Request' = '1' } }
    if ($cookie) { $options.Headers.Cookie = $cookie }
    if ($body) { $options += @{ Body = ConvertTo-Json $body; ContentType = 'application/json' } }
    $answer = Invoke-WebRequest @options
    if ($answer.Headers['Set-Cookie']) { $script:cookie = ($answer.Headers['Set-Cookie'] -join '').Split(';')[0] }
    if ("$($answer.Headers['Content-Type'])" -like 'application/json*') { ConvertFrom-Json $answer.Content }
}

# RFC 6238
function Get-Code([string] $key) {
    $bits = -join ($key.ToCharArray() | ForEach-Object { [Convert]::ToString('ABCDEFGHIJKLMNOPQRSTUVWXYZ234567'.IndexOf($_), 2).PadLeft(5, '0') })
    $bytes = [byte[]] @(for ($i = 0; $i + 8 -le $bits.Length; $i += 8) { [Convert]::ToByte($bits.Substring($i, 8), 2) })
    $counter = [BitConverter]::GetBytes([long] [Math]::Floor([DateTimeOffset]::UtcNow.ToUnixTimeSeconds() / 30))
    [Array]::Reverse($counter)
    $hash = [Security.Cryptography.HMACSHA1]::HashData($bytes, $counter)
    $part = $hash[($hash[-1] -band 15)..(($hash[-1] -band 15) + 3)]
    $part[0] = $part[0] -band 127
    [Array]::Reverse($part)
    ([BitConverter]::ToUInt32([byte[]] $part) % 1000000).ToString('D6')
}

function Wait-Until([string] $what, [scriptblock] $check) {
    for ($i = 0; $i -lt 40; $i++) {
        if (& $check) { return "OK: $what" }
        Start-Sleep 5
    }
    throw "Not so after 200 seconds: $what"
}

$page = Invoke-WebRequest "$Hub/"
if ($page.Content -notlike '*<html*') { throw 'The start page is no page.' }
'OK: the start page'

Send POST 'api/link' @{ token = $Link.Split('#')[1] } | Out-Null
$setUp = Send GET 'api/set-up'
if (-not $setUp.needsCode) { throw 'The hub is in test mode.' }
Send POST 'api/set-up' @{ password = "Invented-$([guid]::NewGuid())"; code = Get-Code $setUp.key } | Out-Null
"OK: $((Send GET 'api/session').name) chose a password and an authenticator app"

# The audit log has the address of a refused sign-in. The hub must not believe the one that the client invents
$answer = Invoke-WebRequest "$Hub/api/sign-in/local" -Method POST -SkipHttpErrorCheck -ContentType application/json -Body '{"userName":"nobody","password":"invented"}' `
    -Headers @{ 'X-Vardhall-Request' = '1'; 'X-Forwarded-For' = '198.51.100.1' }
if ($answer.StatusCode -ne 401) { throw "The wrong sign-in got $($answer.StatusCode) and not 401." }
$seen = (Send GET 'api/audit').lines | Where-Object action -Like 'Sign-in refused*' | ForEach-Object address
if ("$seen" -ne $Address) { throw "The audit log has the address '$seen' and not the one of the client, $Address." }
"OK: the audit log has the address of the client, $seen"

Wait-Until 'all plugins work' {
    $script:plugins = (Send GET 'api/plugins').content
    $plugins.Count -eq 5 -and -not ($plugins | Where-Object state -NE 'Working')
}
$plugins | ForEach-Object { "    $($_.name): $($_.state) $($_.reason)" }

Wait-Until 'the rule of the file is there' { (Send GET 'api/rules/own' | ConvertTo-Json -Depth 20) -like '*Kernel headers*rules.json*' }

$day = [DateTime]::UtcNow.AddDays(7).ToString('yyyy-MM-dd')
foreach ($purpose in 'Upload', 'Read') {
    (Send POST 'api/keys' @{ name = "Test $purpose"; purpose = $purpose; expiresOn = $day }).key | Set-Content "/keys/$purpose" -NoNewline
}
'OK: the keys are made'
