#Requires -Version 7.4
#Requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.5.0' }

# Runs the existing SBOM tools on samples and compares the result with lists checked by hand.
# It must pass before a tool is upgraded.

BeforeAll {
    $ErrorActionPreference = 'Stop'
    $PSNativeCommandUseErrorActionPreference = $true
    Set-StrictMode -Version Latest

    $output = Join-Path ([IO.Path]::GetTempPath()) "vardhall-$(New-Guid)"
    $null = New-Item -ItemType Directory -Path $output

    function Read-Component {
        param([Parameter(Mandatory)] [string] $FileName)

        $pending = [Collections.Generic.Queue[object]]::new()
        $pending.Enqueue((Get-Content $FileName -Raw | ConvertFrom-Json -AsHashtable))

        while ($pending.Count -gt 0) {
            foreach ($component in $pending.Dequeue()['components']) {
                $component
                $pending.Enqueue($component)
            }
        }
    }
}

AfterAll {
    Remove-Item $output -Recurse -Force
}

Describe 'CycloneDX npm' {
    BeforeAll {
        docker build --quiet --tag vardhall-test-npm "$PSScriptRoot/npm" | Out-Null
        $arguments = @(
            'run', '--rm', '--network', 'none'
            '--volume', "$PSScriptRoot/npm/sample:/project:ro"
            '--volume', "${output}:/out"
            'vardhall-test-npm', 'cyclonedx-npm', '--package-lock-only', '--output-reproducible'
        )

        docker @arguments --ignore-npm-errors --output-file /out/npm.json
        docker @arguments --ignore-npm-errors --output-file /out/npm-again.json
        $components = Read-Component "$output/npm.json"
    }

    It 'Lists every package of the lock file and marks the development ones' {
        $actual = $components | ForEach-Object {
            $names = @($_['properties'] | ForEach-Object { $_['name'] })
            $scope = $names -contains 'cdx:npm:package:development' ? 'development' : 'runtime'
            "$scope $(($_['purl'] -split '\?')[0])"
        }

        $expected = Get-Content "$PSScriptRoot/npm/expected.txt"
        Compare-Object $expected ($actual | Sort-Object -Unique) | Out-String | Should -BeNullOrEmpty
    }

    It 'Writes the same file twice' {
        (Get-FileHash "$output/npm-again.json").Hash | Should -Be (Get-FileHash "$output/npm.json").Hash
    }

    It 'Stops at a peer dependency out of range unless npm errors are ignored' {
        $PSNativeCommandUseErrorActionPreference = $false
        $messages = docker @arguments --output-file /out/strict.json 2>&1 | Out-String

        $LASTEXITCODE | Should -Not -Be 0
        $messages | Should -Match 'ELSPROBLEMS'
    }
}

Describe 'CycloneDX Python' {
    BeforeAll {
        docker build --quiet --tag vardhall-test-python "$PSScriptRoot/python" | Out-Null
        $run = @('run', '--rm', '--network', 'none', '--volume', "${output}:/out", 'vardhall-test-python')

        function Read-PythonSbom {
            param([Parameter(Mandatory)] [string] $FileName, [Parameter(Mandatory)] [string[]] $Source)

            docker @run cyclonedx-py @Source --output-reproducible --output-file "/out/$FileName"
            Read-Component "$output/$FileName" | ForEach-Object { $_['purl'] }
        }

        # Package URLs have the name in lower case, with a dash for each separator
        function Get-InstalledPackage {
            param([Parameter(Mandatory)] [string] $Environment)

            docker @run pip --python "$Environment/bin/python" list --format json | ConvertFrom-Json | ForEach-Object {
                "pkg:pypi/$(($_.name -replace '[-_.]+', '-').ToLowerInvariant())@$($_.version)"
            }
        }

        $expected = Get-Content "$PSScriptRoot/python/expected.txt"
        $listed = Read-PythonSbom 'python.json' 'environment', '/app/bin/python'
    }

    It 'Has an expected list equal to what pip installed' {
        Compare-Object $expected (Get-InstalledPackage '/app') | Out-String | Should -BeNullOrEmpty
    }

    It 'Lists every installed package and nothing more' {
        Compare-Object $expected $listed | Out-String | Should -BeNullOrEmpty
    }

    It 'Writes the same file twice' {
        $null = Read-PythonSbom 'python-again.json' 'environment', '/app/bin/python'

        (Get-FileHash "$output/python-again.json").Hash | Should -Be (Get-FileHash "$output/python.json").Hash
    }

    It 'Lists no development packages when they are not installed' {
        $development = Get-InstalledPackage '/app-dev' | Where-Object { $_ -notin $expected }

        $development | Should -Contain 'pkg:pypi/pytest@9.2.0'
        $listed | Where-Object { $_ -in $development } | Should -BeNullOrEmpty
    }

    It 'Lists development packages like the others when they are installed' {
        $withDevelopment = Read-PythonSbom 'python-dev.json' 'environment', '/app-dev/bin/python'

        Compare-Object (Get-InstalledPackage '/app-dev') $withDevelopment | Out-String | Should -BeNullOrEmpty
    }

    It 'Misses indirect packages when it reads only requirements.txt, and lists one that is not installed' {
        $direct = Read-PythonSbom 'python-requirements.json' 'requirements', 'requirements.txt'

        $expected | Where-Object { $_ -notin $direct } | Should -Contain 'pkg:pypi/urllib3@2.8.1'
        $direct | Where-Object { $_ -notin $expected } | Should -Be 'pkg:pypi/colorama@0.4.6'
    }

    It 'Lists a package that is not installed when it reads the lock file' {
        $locked = Read-PythonSbom 'python-lock.json' 'requirements', 'requirements.lock'

        $expected | Where-Object { $_ -notin $locked } | Should -BeNullOrEmpty
        $locked | Where-Object { $_ -notin $expected } | Should -Be 'pkg:pypi/colorama@0.4.6'
    }
}

Describe 'Syft on a system' {
    BeforeAll {
        docker build --quiet --tag vardhall-test-syft "$PSScriptRoot/syft" | Out-Null
        docker build --quiet --tag vardhall-test-image "$PSScriptRoot/image/sample" | Out-Null

        docker save --output "$output/image.tar" vardhall-test-image
        docker run --rm --network none --env SYFT_FILE_METADATA_SELECTION=none --volume "${output}:/out" vardhall-test-syft `
            docker-archive:/out/image.tar --quiet --output cyclonedx-json=/out/image.json
        $components = Read-Component "$output/image.json"
    }

    It 'Names the operating system and its version' {
        $system = $components | Where-Object { $_['type'] -eq 'operating-system' }

        "$($system['name']) $($system['version'])" | Should -Be 'ubuntu 26.04'
    }

    It 'Lists no single files' {
        @($components | Where-Object { $_['type'] -eq 'file' }).Count | Should -Be 0
    }

    It 'Lists every package of the operating system' {
        $installed = docker run --rm vardhall-test-image dpkg-query --show --showformat '${Package} ${Version}\n'
        $listed = $components | Where-Object { "$($_['purl'])" -like 'pkg:deb/*' } | ForEach-Object { "$($_['name']) $($_['version'])" }

        Compare-Object $installed $listed | Out-String | Should -BeNullOrEmpty
    }

    It 'Lists <_>, installed without the package manager' -ForEach (Get-Content "$PSScriptRoot/image/expected.txt") {
        $components | ForEach-Object { ("$($_['purl'])" -split '\?')[0] } | Should -Contain $_
    }
}
