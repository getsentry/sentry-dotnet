. $PSScriptRoot/pester.ps1

$global:longTermFramework = 'net10.0'
$global:previousFramework = 'net10.0'
$global:latestFramework = 'net11.0'
$global:currentFrameworks = @($previousFramework, $latestFramework)
# MSBuild reads the environment variable as the SentryUseCLIv4 property
$global:sentryCLIv4 = $env:SentryUseCLIv4 -eq 'true'

AfterAll {
    Pop-Location
    if (-not (Test-Path env:CI))
    {
        $env:NUGET_PACKAGES = $originalNugetPackages
    }
}

BeforeAll {
    Push-Location $PSScriptRoot
    if (-not $sentryCLIv4)
    {
        $env:SENTRY_LOG_LEVEL = 'debug';
    }

    # Local packs reuse released version numbers, so keep them out of the shared NuGet cache
    if (-not (Test-Path env:CI))
    {
        $originalNugetPackages = $env:NUGET_PACKAGES
        $env:NUGET_PACKAGES = "$PSScriptRoot/.nuget/packages"
    }

    function GetAndroidTpv($framework)
    {
        switch ($framework) {
            'net10.0' { return '36.0' }  # matches PreviousAndroidTfm (net10.0-android36.0)
            'net11.0' { return '37.0' }  # matches LatestAndroidTfm (net11.0-android37.0)
            default { throw "Unsupported framework '$framework' for Android target platform version." }
        }
    }

    function GetIosTpv($framework)
    {
        switch ($framework) {
            'net10.0' { return '26' }     # matches PreviousIosTfm / PreviousMacCatalystTfm
            'net11.0' { return '27.2' }   # matches LatestIosTfm / LatestMacCatalystTfm
            default { throw "Unsupported framework '$framework' for iOS target platform version." }
        }
    }

    function GetSentryPackageVersion()
    {
        if (-not $script:SentryPackageVersion)
        {
            if (Test-Path env:CI)
            {
                # The publishing build runs these tests in a sparse checkout holding only the built packages
                $package = Get-ChildItem "$PSScriptRoot/../src/Sentry/bin/Release/Sentry.*.nupkg" -File | Select-Object -First 1
                if (-not $package)
                {
                    throw "No Sentry package found in src/Sentry/bin/Release"
                }
                $version = $package.Name -replace '^Sentry\.(.+)\.nupkg$', '$1'
            }
            else
            {
                $output = dotnet msbuild "$PSScriptRoot/../src/Sentry/Sentry.csproj" -p:Configuration=Release -getProperty:Version 2>&1 | ForEach-Object { "$_".Trim() }
                $version = $output | Where-Object { $_ -match '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$' } | Select-Object -Last 1
                if ($LASTEXITCODE -ne 0 -or -not $version)
                {
                    throw "Could not evaluate the Sentry package version (exit code $LASTEXITCODE):`n$($output -join "`n")"
                }
            }
            $script:SentryPackageVersion = $version
            Write-Host "Sentry package version: $script:SentryPackageVersion"
        }
        return $script:SentryPackageVersion
    }

    function RegisterLocalPackage([string] $name)
    {
        $packageVersion = GetSentryPackageVersion
        $packagePath = "$PSScriptRoot/../src/$name/bin/Release/$name.$packageVersion.nupkg"
        if (-not (Test-Path env:CI))
        {
            Write-Host "Packaging $name, expected output path: $packagePath"
            # Exclude Windows TFMs when not packing on Windows. MAUI 11 generates a
            # .pri via the Windows-only makepri.exe. The Windows assets
            # aren't needed by the mobile and console apps these tests exercise.
            $packArgs = @("$PSScriptRoot/../src/$name", '-c', 'Release', '--nologo',
                "-p:Version=$packageVersion", '-p:IsPackable=true')
            if (-not $IsWindows)
            {
                $packArgs += '-p:NO_WINDOWS=true'
            }
            dotnet pack $packArgs | ForEach-Object { Write-Host $_ }
            if ($LASTEXITCODE -ne 0)
            {
                throw "Failed to package $name."
            }
        }
        Write-Host "Using package $packagePath - $((Get-Item $packagePath).Length) bytes"

        dotnet nuget push $packagePath --source integration-test | ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0)
        {
            throw "Failed to add package $name to a local nuget source."
        }

        # We need to remove the package from cache or it won't re resolved properly
        $packagesDir = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$HOME/.nuget/packages" }
        Remove-Item -Path "$packagesDir/$($name.ToLower())/$packageVersion" -Recurse -Force -ErrorAction SilentlyContinue
    }

    function ResetLocalPackages()
    {
        Remove-Item -Path "$PSScriptRoot/packages" -Recurse -Force -ErrorAction SilentlyContinue
        New-Item -ItemType Directory -Path "$PSScriptRoot/packages" | Out-Null
        RegisterLocalPackage 'Sentry'
    }

    function RunDotnetWithSentryCLI([string] $action, [string]$project, [bool]$Symbols, [bool]$Sources, [string]$TargetFramework, [switch]$OmitFrameworkArgument, [string[]]$Properties = @())
    {
        $rootDir = $PSScriptRoot
        $frameworkArgs = $OmitFrameworkArgument ? @() : @('--framework', $TargetFramework)
        $cliArgs = $sentryCLIv4 ? @('/p:SentryCLIUploadOptions=--json') : @()

        $result = Invoke-SentryServer {
            Param([string]$url)
            Write-Host "::group::${action}ing $project"
            try
            {
                dotnet $action $project `
                    -c Release `
                    --nologo `
                    @frameworkArgs `
                    /p:SentryUploadSymbols=$Symbols `
                    /p:SentryUploadSources=$Sources `
                    /p:SentryOrg=org `
                    /p:SentryProject=project `
                    /p:SentryUrl=$url `
                    /p:SentryAuthToken=dummy `
                    @cliArgs `
                    /p:SentryProGuardUUID=a5fb4278-bcb5-4464-8585-d811dc3c3959 `
                    @Properties `
                | ForEach-Object {
                    if ($_ -match "^Time Elapsed ")
                    {
                        "Time Elapsed [value removed]"
                    }
                    elseif ($_ -match "\[[0-9/]+\]")
                    {
                        # Skip lines like `[102/103] Sentry.Samples.Maui.dll -> Sentry.Samples.Maui.dll.so`
                    }
                    else
                    {
                        "$_".Replace('\', '/').Replace($rootDir, '')
                    }
                }
                | ForEach-Object {
                    Write-Host "  $_"
                    $_
                }
            }
            finally
            {
                Write-Host "::endgroup::"
            }
        }

        if ($action -eq "build")
        {
            $result.ScriptOutput | Should -Contain 'Build succeeded.'
        }
        elseif ($action -eq "publish")
        {
            $result.ScriptOutput | Should -AnyElementMatch "($((Get-Item $project).Basename) -> |Created the package: ).*$project/bin/Release/$TargetFramework/.*publish.*"
        }
        $result.ScriptOutput | Should -Not -AnyElementMatch "Preparing upload to Sentry for project 'Sentry'"
        # Sentry CLI 4 copes without these two, which the dummy Sentry server doesn't implement
        $result.ServerStdErr | Where-Object { $_ -notmatch "no API matched GET '/api/0/(users/me|organizations/org)/'" } | Should -BeNullOrEmpty
        $result
    }

    function UploadedDebugIds($result)
    {
        foreach ($match in ($result.ScriptOutput -join "`n" | Select-String '"name": "([^"]+)",\s*"debugId": "([^"]+)"' -AllMatches | ForEach-Object Matches))
        {
            @{ name = $match.Groups[1].Value; debug_id = $match.Groups[2].Value }
        }
    }

    function SourceBundleName([string] $debugFile)
    {
        "$([System.IO.Path]::GetFileNameWithoutExtension($debugFile)).src.zip"
    }

    # Sentry CLI 4 names each source bundle after its debug ID, so name it after the debug file with that ID instead
    function UploadedFiles($result)
    {
        $debugFiles = @{}
        UploadedDebugIds $result `
        | Where-Object { $_.name -notlike '*.src.zip' } `
        | Sort-Object { $_.name.Length } -Descending `
        | ForEach-Object { $debugFiles[$_.debug_id] = $_.name }
        $result.UploadedDebugFiles() | ForEach-Object {
            $debugFile = $_ -match '^([0-9a-f-]+)\.src\.zip$' ? $debugFiles[$Matches[1]] : $null
            $debugFile ? (SourceBundleName $debugFile) : $_
        } | Sort-Object -Unique
    }

    function WithSourceBundle([string[]] $files, [string[]] $bundledFiles)
    {
        ($sentryCLIv4 ? @($files) + ($bundledFiles | ForEach-Object { SourceBundleName $_ }) : $files) | Sort-Object -Unique
    }

    # Match on the PDB GUID: IL stripping rewrites the stamp in the CodeView entries
    function UploadedPdbsNotMatching($result, [System.IO.FileInfo[]] $assemblies)
    {
        $shippedGuids = $assemblies | ForEach-Object {
            $reader = [System.Reflection.PortableExecutable.PEReader]::new([System.IO.File]::OpenRead($_.FullName))
            try
            {
                $reader.ReadDebugDirectory() | Where-Object Type -EQ CodeView | ForEach-Object {
                    "$($reader.ReadCodeViewDebugDirectoryData($_).Guid)"
                }
            }
            finally
            {
                $reader.Dispose()
            }
        }
        if ($sentryCLIv4)
        {
            $uploaded = UploadedDebugIds $result
            $uploaded | Should -Not -BeNullOrEmpty
        }
        else
        {
            $uploaded = $result.ScriptOutput `
            | Select-String 'json body: (\{.*"debug_id".*\})$' `
            | ForEach-Object { ($_.Matches[0].Groups[1].Value | ConvertFrom-Json -AsHashtable).Values }
        }
        $uploaded `
        | Where-Object { $_.name -match '\.(pdb|src\.zip)$' -and $shippedGuids -notcontains $_.debug_id.Substring(0, 36) } `
        | ForEach-Object { $_.name }
    }

    function AddPackageReference([string] $projectPath, [string] $package)
    {
        Push-Location $projectPath
        try
        {
            dotnet restore /p:CheckEolTargetFramework=false | ForEach-Object { Write-Host $_ }
            if ($LASTEXITCODE -ne 0)
            {
                throw "Failed to restore the test app project."
            }

            $packageVersion = GetSentryPackageVersion
            dotnet add package $package --source $PSScriptRoot/packages --version $packageVersion --no-restore | ForEach-Object { Write-Host $_ }
            if ($LASTEXITCODE -ne 0)
            {
                throw "Failed to add package dependency to the test app project."
            }
        }
        finally
        {
            Pop-Location
        }
    }
    function DotnetNew([string] $type, [string] $name, [string] $framework)
    {
        Remove-Item -Path $name -Recurse -Force -ErrorAction SilentlyContinue
        dotnet new $type --output $name --framework $framework | ForEach-Object { Write-Host $_ }
        if ($LASTEXITCODE -ne 0)
        {
            throw "Failed to create the test app '$name' from template '$type'."
        }

        if ($type -eq 'maui')
        {
                            @"
<Project>
  <PropertyGroup>
      <SentryUploadAndroidProguardMapping>true</SentryUploadAndroidProguardMapping>
      <AndroidLinkTool Condition=`" '`$(AndroidLinkTool)' == '' `">r8</AndroidLinkTool>
      <AndroidDexTool Condition=`" '`$(AndroidDexTool)' == '' `">d8</AndroidDexTool>
      <MtouchUseLlvm Condition=`"'`$(Configuration)' == 'Release'`">false</MtouchUseLlvm>
  </PropertyGroup>
</Project>
"@ | Out-File $name/Directory.Build.props
        }

        if ($type -eq 'console')
        {
            AddPackageReference $name 'Sentry'
            @"
<Project>
  <PropertyGroup>
    <PublishAot>true</PublishAot>
  </PropertyGroup>
</Project>
"@ | Out-File $name/Directory.Build.props
        }
    }
}
