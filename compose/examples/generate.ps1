# Makes many invented SBOMs, uploads them and says what the invented environments run. It runs inside the Compose project, and docs/wiki/Try-it.md shows how.
# The names of products and customers are invented. The packages are real and public, and the older ones have known vulnerabilities.
# The same numbers always give the same content, so it can run again. With -FromOsv, the content depends on what OSV knows today.
#Requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateRange(1, 200)] [int] $Products = 10,
    [ValidateRange(2, 20)] [int] $Versions = 4,
    [ValidateRange(1, 100)] [int] $Environments = 8,
    [ValidateRange(1, 8)] [int] $ParallelUploads = 4,
    # Asks osv.dev for the versions with the most known vulnerabilities. It sends only the names of the public packages below
    [switch] $FromOsv,
    [string] $Hub = 'http://hub:8080'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

foreach ($name in 'VARDHALL_HUB_KEY', 'VARDHALL_LINK_KEY') {
    if (-not [Environment]::GetEnvironmentVariable($name)) {
        throw "Set $name first. The page ""Keys"" makes one key for uploading SBOMs, and one for reporting what runs."
    }
}

$productNames = 'shop-web', 'billing', 'warehouse', 'planning', 'reports', 'identity', 'search', 'mailer', 'payments', 'archive'
$customers = 'contoso', 'fabrikam', 'northwind', 'adventure-works'
$stages = 'production', 'test'
$suites = 'contoso-commerce', 'contoso-logistics', 'contoso-office'

# From old to new. A later version of a product has later packages
$nuget = [ordered]@{
    'Newtonsoft.Json'                 = '12.0.1', '13.0.1', '13.0.3'
    'System.Text.Json'                = '8.0.0', '8.0.4', '8.0.5'
    'Microsoft.Data.SqlClient'        = '5.1.0', '5.1.3', '5.2.2'
    'Azure.Identity'                  = '1.10.0', '1.11.0', '1.12.0'
    'System.IdentityModel.Tokens.Jwt' = '6.30.0', '7.1.2', '8.0.1'
    'SixLabors.ImageSharp'            = '3.1.2', '3.1.5', '3.1.7'
    'Npgsql'                          = '8.0.2', '8.0.3', '9.0.2'
    'MessagePack'                     = '2.5.140', '2.5.187', '3.1.0'
    'RestSharp'                       = '110.2.0', '111.4.1', '112.1.0'
    'Serilog'                         = '3.1.1', '4.0.0', '4.2.0'
    'Dapper'                          = '2.0.123', '2.1.24', '2.1.35'
    'Polly'                           = '8.2.0', '8.4.0', '8.5.0'
}
$npm = [ordered]@{
    'lodash'       = '4.17.15', '4.17.20', '4.17.21'
    'axios'        = '0.21.1', '1.6.0', '1.7.9'
    'express'      = '4.17.1', '4.19.2', '4.21.2'
    'minimist'     = '1.2.5', '1.2.6', '1.2.8'
    'jsonwebtoken' = '8.5.1', '9.0.0', '9.0.2'
    'ws'           = '8.13.0', '8.17.1', '8.18.0'
    'moment'       = '2.29.1', '2.29.4', '2.30.1'
    'next'         = '14.1.0', '14.2.10', '14.2.25'
    'react'        = '17.0.2', '18.2.0', '18.3.1'
    'semver'       = '7.3.7', '7.5.2', '7.6.3'
}

# Three versions, from old to new: the one with the most vulnerabilities, one with about half of them, and the newest one with the fewest
function Find-Version([string] $package, [string] $purlType) {
    $all = $purlType -eq 'nuget' ? (Invoke-RestMethod "https://api.nuget.org/v3-flatcontainer/$($package.ToLowerInvariant())/index.json").versions
        : (Invoke-RestMethod "https://registry.npmjs.org/$package" -Headers @{ Accept = 'application/vnd.npm.install-v1+json' }).versions.PSObject.Properties.Name
    # Without previews. OSV takes a thousand questions at once
    $all = @($all | Where-Object { $_ -match '^\d+\.\d+\.\d+$' } | Sort-Object { [version]$_ } | Select-Object -Last 1000)
    $questions = @{ queries = @($all | ForEach-Object { @{ package = @{ purl = "pkg:$purlType/$package@$_" } } }) } | ConvertTo-Json -Depth 5
    $answers = (Invoke-RestMethod https://api.osv.dev/v1/querybatch -Method Post -Body $questions -ContentType application/json).results
    $counts = @(foreach ($answer in $answers) { $answer.PSObject.Properties['vulns'] ? $answer.vulns.Count : 0 })

    $most = ($counts | Measure-Object -Maximum).Maximum
    $first = [Array]::LastIndexOf($counts, [int]$most)
    $rest = @($first..($all.Count - 1))
    $fewest = ($rest | ForEach-Object { $counts[$_] } | Measure-Object -Minimum).Minimum
    $last = $rest | Where-Object { $counts[$_] -eq $fewest } | Select-Object -Last 1
    $middle = $first..$last | Sort-Object { [Math]::Abs($counts[$_] - $most / 2) }, { $_ } | Select-Object -First 1
    Write-Host "$package, known vulnerabilities: $most in $($all[$first]), $($counts[$middle]) in $($all[$middle]), $($counts[$last]) in $($all[$last])"
    $all[$first], $all[$middle], $all[$last]
}

if ($FromOsv) {
    foreach ($name in @($nuget.Keys)) { $nuget[$name] = Find-Version $name nuget }
    foreach ($name in @($npm.Keys)) { $npm[$name] = Find-Version $name npm }
}

$systems = @(
    @{ Version = '20.04'; Packages = [ordered]@{ openssl = '1.1.1f-1ubuntu2.20'; curl = '7.68.0-1ubuntu2.18' } }
    @{ Version = '22.04'; Packages = [ordered]@{ openssl = '3.0.2-0ubuntu1.10'; curl = '7.81.0-1ubuntu1.13' } }
    @{ Version = '24.04'; Packages = [ordered]@{ openssl = '3.0.13-0ubuntu3.4'; curl = '8.5.0-2ubuntu10.6' } }
    @{ Version = '25.10'; Packages = [ordered]@{ openssl = '3.5.3-1ubuntu2'; curl = '8.14.1-2ubuntu1.2' } }
    @{ Version = '26.04'; Packages = [ordered]@{ openssl = '3.5.5-1ubuntu3.4'; curl = '8.18.0-1ubuntu2.4' } }
)
# The lowest version of each line, as "vardhall collect" writes it
$dotNet = '6.0.0', '8.0.0', '10.0.0'
$node = '18.20.4', '22.0.0', '24.0.0', '26.0.0'
$charts = @(
    @('policy/v1beta1', 'PodDisruptionBudget'), @('autoscaling/v2beta2', 'HorizontalPodAutoscaler'), @('batch/v1beta1', 'CronJob')
    @('flowcontrol.apiserver.k8s.io/v1beta3', 'FlowSchema'), @('resource.k8s.io/v1beta1', 'ResourceClaim'), @('storage.k8s.io/v1beta1', 'VolumeAttributesClass')
)

$folder = Join-Path ([IO.Path]::GetTempPath()) "vardhall-$(New-Guid)"
$environmentFolder = Join-Path $folder 'environments'
New-Item $environmentFolder -ItemType Directory | Out-Null
$uploads = [Collections.Generic.List[object]]::new()
$places = [Collections.Generic.List[object]]::new()

# Which of the choices a version of a product has. Every fourth product is one step behind, so its newest build still has old packages
function Get-Step([int] $version, [int] $count, [int] $product, [int] $index = 0) {
    # The first version has the first choice, and the last version the last one
    $step = [Math]::Round($version * ($count - 1) / ($Versions - 1))
    if (($product + $index) % 4 -eq 0) { $step-- }
    [Math]::Clamp([int]$step, 0, $count - 1)
}

function Get-Repository([int] $product) { "registry.example.com/apps/$(Get-ProductName $product)" }

function Get-ProductName([int] $product) {
    $round = [int][Math]::Floor($product / $productNames.Count)
    $productNames[$product % $productNames.Count] + ($round -gt 0 ? "-$($round + 1)" : '')
}

# The first half is version 1, the second half version 2
function Get-Version([int] $version) {
    $half = [int][Math]::Ceiling($Versions / 2)
    $version -lt $half ? "1.$version.0" : "2.$($version - $half).0"
}

function New-Sbom([string] $type, [string] $name, [string] $version, [object[]] $components, [object[]] $properties = @()) {
    $subject = @{ type = $type; 'bom-ref' = 'subject'; name = $name }
    if ($version) { $subject.version = $version }
    [ordered]@{
        bomFormat = 'CycloneDX'; specVersion = '1.6'; version = 1
        metadata = @{ timestamp = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ'); component = $subject; properties = $properties }
        components = $components
    }
}

function New-Component([string] $type, [string] $name, [string] $version, [string] $purl, [string] $cpe, [object[]] $properties) {
    $component = @{ type = $type; 'bom-ref' = "$type/$name@$version"; name = $name; version = $version }
    if ($purl) { $component.purl = $purl }
    if ($cpe) { $component.cpe = $cpe }
    if ($properties) { $component.properties = $properties }
    $component
}

function Save-Sbom($sbom, [string] $file) { $sbom | ConvertTo-Json -Depth 10 | Set-Content $file }

function Add-Upload([string] $file, [string] $name, [int] $version, [string] $tag = (Get-Version $version)) {
    $uploads.Add(@{ File = $file; Name = $name; Version = $tag; Line = $tag.Split('.')[0]; IsLatest = $version -eq $Versions - 1 })
}

function Add-Build([string] $type, [string] $name, [int] $version, [object[]] $components) {
    $file = Join-Path $folder "build-$($uploads.Count).cdx.json"
    Save-Sbom (New-Sbom $type $name (Get-Version $version) $components) $file
    Add-Upload $file $name $version
}

function Select-Package($packages, [string] $purlType, [int] $product, [int] $version) {
    $index = 0
    foreach ($entry in $packages.GetEnumerator()) {
        if (($product * 7 + $index * 3) % 5 -lt 3) {
            $number = $entry.Value[(Get-Step $version $entry.Value.Count $product $index)]
            New-Component library $entry.Key $number "pkg:$purlType/$($entry.Key)@$number"
        }

        $index++
    }
}

foreach ($product in 0..($Products - 1)) {
    $name = Get-ProductName $product
    foreach ($version in 0..($Versions - 1)) {
        $system = $systems[(Get-Step $version $systems.Count $product)]
        $runtime = $dotNet[(Get-Step $version $dotNet.Count $product 1)]
        $nodeVersion = $node[(Get-Step $version $node.Count $product 2)]
        $distribution = "distro=ubuntu-$($system.Version)"
        $content = @(
            New-Component operating-system ubuntu $system.Version
            foreach ($package in $system.Packages.GetEnumerator()) { New-Component library $package.Key $package.Value "pkg:deb/ubuntu/$($package.Key)@$($package.Value)?$distribution" }
            New-Component framework Microsoft.NETCore.App $runtime
            New-Component application node $nodeVersion "pkg:generic/node@$nodeVersion" "cpe:2.3:a:nodejs:node.js:${nodeVersion}:*:*:*:*:*:*:*"
        )
        Add-Build container (Get-Repository $product) $version $content

        $content = @(
            Select-Package $nuget nuget $product $version
            New-Component library Contoso.Shared (Get-Version $version) "pkg:nuget/Contoso.Shared@$(Get-Version $version)"
            # Nobody can say what these are, so they are not checked
            if ($product % 3 -eq 0) { New-Component library legacy.dll 1.0.0 -properties @{ name = 'vardhall:identified'; value = 'false' } }
        )
        Add-Build application "$name-api" $version $content

        if ($product % 2 -eq 0) {
            Add-Build application "$name-ui" $version @(Select-Package $npm npm $product $version)
        }

        if ($product % 3 -eq 0) {
            # An older version of the chart uses more of the APIs that go away
            $apis = @(, @('apps/v1', 'Deployment')) + @($charts | Select-Object -Skip ([Math]::Min($version + $product % 2, $charts.Count - 1)))
            $manifests = Join-Path $folder 'manifests.yaml'
            $apis | ForEach-Object { "---`napiVersion: $($_[0])`nkind: $($_[1])`nmetadata: { name: $name }" } | Set-Content $manifests
            $file = Join-Path $folder "chart-$product-$version.cdx.json"
            vardhall apis --manifests $manifests --name "$name-chart" --version (Get-Version $version) --out $file | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "The chart of $name could not be made." }
            Add-Upload $file "$name-chart" $version
        }
    }
}

# What every environment of a cluster shares
$ingress = 'registry.example.com/platform/ingress'
Add-Build container $ingress ($Versions - 1) @(New-Component library openssl 3.0.2-0ubuntu1.10 'pkg:deb/ubuntu/openssl@3.0.2-0ubuntu1.10?distro=ubuntu-22.04'; New-Component operating-system ubuntu 22.04)

foreach ($suite in 0..([Math]::Min($suites.Count, $Products) - 1)) {
    foreach ($version in 0..($Versions - 1)) {
        $components = [Collections.Generic.List[object]]::new()
        $dependencies = [Collections.Generic.List[object]]::new()
        $containers = [Collections.Generic.List[string]]::new()
        for ($product = $suite; $product -lt $Products; $product += $suites.Count) {
            $container = New-Component container (Get-Repository $product) (Get-Version $version)
            $applications = @("$(Get-ProductName $product)-api"; if ($product % 2 -eq 0) { "$(Get-ProductName $product)-ui" }) | ForEach-Object { New-Component application $_ (Get-Version $version) }
            $components.Add($container)
            $applications | ForEach-Object { $components.Add($_) }
            $containers.Add($container.'bom-ref')
            $dependencies.Add(@{ ref = $container.'bom-ref'; dependsOn = @($applications.'bom-ref') })
        }

        $sbom = New-Sbom platform $suites[$suite] (Get-Version $version) $components @(@{ name = 'vardhall:bundle'; value = 'true' })
        $sbom.dependencies = @(@{ ref = 'subject'; dependsOn = $containers }) + $dependencies
        $file = Join-Path $folder "bundle-$suite-$version.cdx.json"
        Save-Sbom $sbom $file
        Add-Upload $file $suites[$suite] $version
    }
}

function Save-Environment([string] $name, [string] $kind, [string] $cluster, [object[]] $containers) {
    $properties = @(
        @{ name = 'vardhall:environment:kind'; value = $kind }
        if ($cluster) { @{ name = 'vardhall:environment:cluster'; value = $cluster } }
    )
    $sbom = New-Sbom platform $name '' $containers $properties
    $sbom.dependencies = @(@{ ref = 'subject'; dependsOn = @($containers.'bom-ref') })
    $sbom.compositions = @(@{ aggregate = 'complete'; assemblies = @('subject') })
    $file = Join-Path $environmentFolder "$($name.Replace('/', '-')).cdx.json"
    Save-Sbom $sbom $file
    $places.Add(@{ Path = "${kind}s/$name"; File = $file })
}

foreach ($cluster in 'cluster-1', 'cluster-2') {
    Save-Environment $cluster cluster '' @(New-Component container $ingress (Get-Version ($Versions - 1)))
}

foreach ($environment in 0..($Environments - 1)) {
    $customer = [int][Math]::Floor($environment / $stages.Count)
    $round = [int][Math]::Floor($customer / $customers.Count)
    $stage = $environment % $stages.Count
    $containers = @(
        foreach ($product in 0..($Products - 1)) {
            # The first customer has everything, the others a part. A test environment is one version ahead of production
            if (($customer -eq 0) -or (($product + $customer) % 3 -ne 0)) {
                $version = [Math]::Clamp($Versions - 2 - ($customer + $product) % ($Versions - 1) + $stage, 0, $Versions - 1)
                New-Component container (Get-Repository $product) (Get-Version $version)
            }
        }

        # Nobody uploaded its SBOM, so what is in it is not known
        if ($environment -eq 0) { New-Component container registry.example.com/tools/diagnostics 0.1.0 }
    )
    $name = "$($customers[$customer % $customers.Count])$($round -gt 0 ? "-$($round + 1)" : '')/$($stages[$stage])"
    Save-Environment $name environment "cluster-$($customer % 2 + 1)" $containers
}

"Uploading $($uploads.Count) SBOMs."
$failures = @($uploads | ForEach-Object -ThrottleLimit $ParallelUploads -Parallel {
        $options = 'upload', '--sbom', $_.File, '--name', $_.Name, '--version', $_.Version, '--line', $_.Line, '--hub', $using:Hub
        if ($_.IsLatest) { $options += '--latest' }
        $output = vardhall @options 2>&1
        if ($LASTEXITCODE -ne 0) { "$($_.Name) $($_.Version): $output" }
    })
if ($failures) {
    $failures | Select-Object -First 5
    throw "$($failures.Count) of $($uploads.Count) uploads failed. It is safe to run this again."
}

"Reporting what $Environments environments run."
$env:VARDHALL_HUB_KEY = $env:VARDHALL_LINK_KEY
foreach ($place in $places) {
    vardhall link $place.Path --from $place.File --hub $Hub
    # 2 is done, but something needs attention
    if ($LASTEXITCODE -notin 0, 2) { throw "What $($place.Path) runs could not be saved." }
}

Remove-Item $folder -Recurse
'Done. The pages show it after five minutes at most.'
