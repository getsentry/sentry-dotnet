# This file contains test cases for https://pester.dev/
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. $PSScriptRoot/common.ps1

Describe 'Console apps (<framework>) - normal build' -ForEach @(
    foreach ($fw in $currentFrameworks) { @{ framework = $fw } }
) {
    BeforeAll {
        ResetLocalPackages
        DotnetNew 'console' 'console-app' $framework
    }

    BeforeEach {
        Remove-Item "./console-app/bin/Release/$framework/*.src.zip" -ErrorAction SilentlyContinue
    }

    It "uploads symbols and sources" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $True $True $framework
        UploadedFiles $result | Should -Be @(WithSourceBundle 'console-app.pdb' 'console-app.pdb')
        if (-not $sentryCLIv4)
        {
            $result.ScriptOutput | Should -AnyElementMatch 'Found 1 debug information file \(1 with embedded sources\)'
            $result.ScriptOutput | Should -AnyElementMatch 'Resolved source code for 0 debug information files'
        }
    }

    It "uploads symbols" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $True $False $framework
        UploadedFiles $result | Should -Be @('console-app.pdb')
        if (-not $sentryCLIv4)
        {
            $result.ScriptOutput | Should -AnyElementMatch 'Found 1 debug information file \(1 with embedded sources\)'
        }
    }

    It "uploads sources" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $False $True $framework
        if ($sentryCLIv4)
        {
            UploadedFiles $result | Should -Be @('console-app.src.zip')
        }
        else
        {
            $result.ScriptOutput | Should -AnyElementMatch 'Skipping embedded source file: .*/console-app/Program.cs'
            $result.UploadedDebugFiles() | Should -BeNullOrEmpty
        }
    }

    It "uploads nothing when disabled" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $False $False $framework
        $result.UploadedDebugFiles() | Should -BeNullOrEmpty
    }

    It "warns that sources can't be uploaded when their paths are mapped" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $True $True $framework -Properties '/p:ContinuousIntegrationBuild=true'
        $result.ScriptOutput | Should -AnyElementMatch 'warning SENTRY2001: .* Set EmbedAllSources=true and SentryUploadSymbols=true .* See https://docs\.sentry\.io/.*#missing-source-context'
        if ($sentryCLIv4)
        {
            UploadedFiles $result | Should -Not -Contain 'console-app.src.zip'
        }
        else
        {
            $result.ScriptOutput | Should -AnyElementMatch 'source file: /_\d*/.*console-app/Program\.cs'
        }
    }

    It "doesn't warn about mapped source paths <when>" -ForEach @(
        @{ when = 'in a normal build'; sources = $True; properties = @() }
        @{ when = 'when sources are embedded'; sources = $True; properties = @('/p:ContinuousIntegrationBuild=true', '/p:EmbedAllSources=true') }
        @{ when = 'when not uploading sources'; sources = $False; properties = @('/p:ContinuousIntegrationBuild=true') }
        @{ when = 'outside source control'; sources = $True; properties = @('/p:ContinuousIntegrationBuild=true', '/p:EnableSourceControlManagerQueries=false') }
    ) {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $True $sources $framework -Properties $properties
        $result.ScriptOutput | Should -Not -AnyElementMatch 'SENTRY2001'
    }

    It "skips uploads when Sentry CLI 4 can't reach the Sentry server" -Skip:(!$sentryCLIv4) {
        $output = dotnet build console-app -c Release --nologo --framework $framework `
            /p:SentryUploadSymbols=true /p:SentryOrg=org /p:SentryProject=project /p:SentryUrl=http://127.0.0.1:59999 /p:SentryAuthToken=dummy `
        | ForEach-Object { Write-Host "  $_"; $_ }
        $LASTEXITCODE | Should -Be 0
        $output | Should -AnyElementMatch 'warning : The Sentry CLI could not reach the Sentry server'
        $output | Should -Not -AnyElementMatch 'Preparing upload to Sentry'
    }

    It "uploads symbols when an earlier trimmed publish left a linked directory" {
        RunDotnetWithSentryCLI 'build' 'console-app' $False $False $framework | Out-Null
        $linked = "./console-app/obj/Release/$framework/linked"
        New-Item -ItemType Directory $linked -Force | Out-Null
        Copy-Item "./console-app/bin/Release/$framework/console-app.pdb" $linked
        try
        {
            $result = RunDotnetWithSentryCLI 'build' 'console-app' $True $False $framework
            UploadedFiles $result | Should -Be @('console-app.pdb')
        }
        finally
        {
            Remove-Item $linked -Recurse -Force
        }
    }
}

# The dummy Sentry server doesn't implement the releases API, so these tests record the CLI arguments instead.
Describe 'Console apps (<framework>) - release creation' -ForEach @(
    @{ framework = $latestFramework }
) {
    BeforeAll {
        ResetLocalPackages
        DotnetNew 'console' 'release-app' $framework
        (Get-Content release-app/release-app.csproj) -replace '</Project>', @'
  <PropertyGroup>
    <InformationalVersion>1.2.3+abcdef</InformationalVersion>
    <IncludeSourceRevisionInInformationalVersion>false</IncludeSourceRevisionInInformationalVersion>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Extensions.Configuration.UserSecrets" Version="10.0.0" />
  </ItemGroup>
</Project>
'@ | Set-Content release-app/release-app.csproj

        $cliLog = Join-Path $PSScriptRoot 'release-app' 'sentry-cli.log'

        function NewSentryCLIStub([string] $infoOutput, [int] $infoExitCode = 0, [string] $failingCommand = 'none')
        {
            if ($IsWindows)
            {
                $stub = Join-Path $PSScriptRoot 'release-app' 'sentry-cli.cmd'
                @(
                    "@echo %* for %SENTRY_ORG%/%SENTRY_PROJECT% telemetry=%SENTRY_CLI_NO_TELEMETRY% >> `"$cliLog`""
                    "@if `"%1`"==`"info`" (echo $infoOutput& exit $infoExitCode)"
                    "@if `"%1 %2`"==`"$failingCommand`" exit 1"
                    '@if "%1 %2"=="release propose-version" (echo {"version": "proposed@1.0"}& exit 0)'
                    '@if "%1 %2"=="releases propose-version" (echo proposed@1.0& exit 0)'
                ) | Set-Content $stub
            }
            else
            {
                $stub = Join-Path $PSScriptRoot 'release-app' 'sentry-cli.sh'
                @(
                    '#!/bin/sh'
                    "echo `"`$* for `$SENTRY_ORG/`$SENTRY_PROJECT telemetry=`$SENTRY_CLI_NO_TELEMETRY`" >> `"$cliLog`""
                    "if [ `"`$1`" = info ]; then echo '$infoOutput'; exit $infoExitCode; fi"
                    "if [ `"`$1 `$2`" = '$failingCommand' ]; then exit 1; fi"
                    'if [ "$1 $2" = "release propose-version" ]; then echo ''{"version": "proposed@1.0"}''; fi'
                    'if [ "$1 $2" = "releases propose-version" ]; then echo proposed@1.0; fi'
                ) | Set-Content $stub
                chmod +x $stub
            }
            $stub
        }

        function BuildWithSentryCLIStub([string[]] $properties, [string] $extraSource, [string] $org = 'org', [string] $stub = (NewSentryCLIStub '"type": "token"'))
        {
            Remove-Item $cliLog -ErrorAction SilentlyContinue
            $extraSourcePath = Join-Path $PSScriptRoot 'release-app' 'Extra.cs'
            if ($extraSource)
            {
                $extraSource | Set-Content $extraSourcePath
            }
            # Not /p:SentryCLI, because the targets can't clear a global property when the CLI isn't configured
            $env:SentryCLI = $stub
            try
            {
                $output = dotnet build release-app -c Release --nologo --framework $framework /p:SentryOrg=$org /p:SentryProject=project @properties | ForEach-Object { Write-Host "  $_"; $_ }
                $LASTEXITCODE | Should -Be 0
            }
            finally
            {
                Remove-Item env:SentryCLI
                Remove-Item $extraSourcePath -ErrorAction SilentlyContinue
            }
            [pscustomobject]@{
                Output   = $output
                CliCalls = @(Get-Content $cliLog -ErrorAction SilentlyContinue)
            }
        }

        # Sentry CLI 3 gets the organization and project as arguments, and Sentry CLI 4 from the environment
        function ReleaseCall([string] $command, [string] $arguments, [string] $org = 'org')
        {
            $sentryCLIv4 `
                ? "^release $command $arguments\s+for $org/project telemetry=1\s*$" `
                : "^releases $($command -replace '^create$', 'new') $arguments\s+--org $org --project project\s+for\b"
        }
    }

    It "creates a release named after the informational version" {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true').CliCalls |
            Should -AnyElementMatch (ReleaseCall 'create' 'release-app@1\.2\.3\+abcdef')
    }

    It "creates a release when MSBuild can't load the type of another assembly attribute" {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:UserSecretsId=sentry-test').CliCalls |
            Should -AnyElementMatch (ReleaseCall 'create' 'release-app@1\.2\.3\+abcdef')
    }

    It "creates a release named after the assembly version when there's no informational version" {
        $result = BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:GenerateAssemblyInformationalVersionAttribute=false', '/p:FileVersion=7.7.7.7'
        $result.CliCalls | Should -AnyElementMatch (ReleaseCall 'create' 'release-app@1\.0\.0\.0')
        $result.Output | Should -Not -AnyElementMatch 'may report .* at runtime'
    }

    It "creates a release named after a hand-written informational version that matches the file version" {
        $result = BuildWithSentryCLIStub @('/p:SentryCreateRelease=true', '/p:GenerateAssemblyInformationalVersionAttribute=false', '/p:FileVersion=7.7.7.7') `
            -extraSource '[assembly: System.Reflection.AssemblyInformationalVersion("7.7.7.7")]'
        $result.CliCalls | Should -AnyElementMatch (ReleaseCall 'create' 'release-app@7\.7\.7\.7')
        if ($IsWindows)
        {
            $result.Output | Should -AnyElementMatch 'may report 1\.0\.0\.0 at runtime'
        }
    }

    It "warns on Windows when the app reads an informational version it doesn't have" {
        $result = BuildWithSentryCLIStub @('/p:SentryCreateRelease=true', '/p:GenerateAssemblyInformationalVersionAttribute=false', '/p:FileVersion=7.7.7.7') `
            -extraSource 'public static class AppVersion { public static string? Get() => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(AppVersion).Assembly)?.InformationalVersion; }'
        if ($IsWindows)
        {
            $result.CliCalls | Should -AnyElementMatch (ReleaseCall 'create' 'release-app@7\.7\.7\.7')
            $result.Output | Should -AnyElementMatch 'may report 1\.0\.0\.0 at runtime'
        }
        else
        {
            $result.CliCalls | Should -AnyElementMatch (ReleaseCall 'create' 'release-app@1\.0\.0\.0')
        }
    }

    It "creates a release named after an informational version that matches the file version" {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:InformationalVersion=7.7.7.7', '/p:FileVersion=7.7.7.7').CliCalls |
            Should -AnyElementMatch (ReleaseCall 'create' 'release-app@7\.7\.7\.7')
    }

    It "creates a release named after the version the Sentry CLI proposes when it can't read the assembly's version" {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:TargetName=missing', '-t:CheckSentryCLI;_CreateSentryRelease').CliCalls |
            Should -AnyElementMatch (ReleaseCall 'create' 'proposed@1\.0')
    }

    It "creates a release and sets commits when only SentrySetCommits is enabled" {
        $calls = (BuildWithSentryCLIStub '/p:SentrySetCommits=true').CliCalls
        $calls | Should -AnyElementMatch (ReleaseCall 'create' 'release-app@1\.2\.3\+abcdef')
        $calls | Should -AnyElementMatch (ReleaseCall 'set-commits' '--auto release-app@1\.2\.3\+abcdef')
    }

    It "doesn't run the Sentry CLI that SentryCLI points at when UseSentryCLI is false" {
        $result = BuildWithSentryCLIStub '/p:UseSentryCLI=false', '/p:SentryUploadSources=true', '/p:SentrySetCommits=true', '/p:SENTRY_RELEASE=app@1.0',
        '/p:SentryUploadAndroidProGuardMapping=true', '/p:AndroidProguardMappingFile=mapping.txt'
        $result.CliCalls | Should -BeNullOrEmpty
        $result.Output | Should -Not -AnyElementMatch 'Preparing (upload|to upload)|Creating Sentry Release|Setting Sentry commits'
    }

    It "uses the organization from .sentryclirc when <reason>" -Skip:(!$sentryCLIv4) -ForEach @(
        @{ reason = "only the project's file has one"; projectOrg = 'org = project-org'; userOrg = ''; expected = 'project-org' }
        @{ reason = "only the user's file has one"; projectOrg = ''; userOrg = 'org = user-org'; expected = 'user-org' }
        @{ reason = 'both files have one'; projectOrg = 'org = project-org'; userOrg = 'org = user-org'; expected = 'project-org' }
    ) {
        $config = Join-Path $PSScriptRoot 'release-app' '.sentryclirc'
        $userConfig = "$TestDrive/user.sentryclirc"
        "[auth]`ntoken=dummy`n[defaults]`nproject = other`n$projectOrg" | Set-Content $config
        "[auth]`ntoken=dummy`n[defaults]`nproject = other`n$userOrg" | Set-Content $userConfig
        try
        {
            (BuildWithSentryCLIStub '/p:SentryCreateRelease=true', "/p:_SentryCLIUserConfig=$userConfig" -org '').CliCalls |
                Should -AnyElementMatch (ReleaseCall 'create' 'release-app@1\.2\.3\+abcdef' $expected)
        }
        finally
        {
            Remove-Item $config -Force
        }
    }

    It "uploads the sources after Sentry has processed the symbols (options: '<options>')" -Skip:(!$sentryCLIv4) -ForEach @(
        @{ options = ''; symbolsWait = '--wait'; sourcesWait = '--no-wait' }
        @{ options = '--wait=60'; symbolsWait = '--wait=60'; sourcesWait = '--wait=60' }
        @{ options = '--no-wait'; symbolsWait = '--no-wait'; sourcesWait = '--no-wait' }
    ) {
        $linked = "./release-app/obj/Release/$framework/linked"
        New-Item -ItemType Directory $linked -Force | Out-Null
        'pdb' | Set-Content "$linked/release-app.pdb"
        try
        {
            $calls = (BuildWithSentryCLIStub '/p:SentryUploadSymbols=true', '/p:SentryUploadSources=true', "/p:SentryCLIUploadOptions=$options",
                '/p:SentryUploadAndroidProGuardMapping=true', '/p:AndroidProguardMappingFile=mapping.txt', '/p:SentryProGuardUUID=a5fb4278-bcb5-4464-8585-d811dc3c3959').CliCalls
        }
        finally
        {
            Remove-Item $linked -Recurse -Force
        }
        $uploads = @($calls -match '^(debug-files|proguard) upload ' -replace '\\', '/' -replace '"' -replace '\s+', ' ' -replace ' for org/project.*$')
        $uploads | Should -Be @(
            "debug-files upload $symbolsWait -t pdb -t portablepdb bin/Release/$framework/"
            "debug-files upload $symbolsWait -t pdb -t portablepdb obj/Release/$framework/linked/release-app.pdb"
            "debug-files upload $sourcesWait --include-sources -t pdb -t portablepdb bin/Release/$framework/"
            "debug-files upload $sourcesWait --include-sources -t pdb -t portablepdb obj/Release/$framework/linked/release-app.pdb"
            'proguard upload --uuid a5fb4278-bcb5-4464-8585-d811dc3c3959 mapping.txt'
        )
    }

    It "turns off Sentry CLI 4's telemetry" -Skip:(!$sentryCLIv4) {
        $calls = (BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:SentryUploadSymbols=true', '/p:SentryUploadSources=true').CliCalls
        $calls | Should -AnyElementMatch '^debug-files upload '
        $calls | Should -Not -AnyElementMatch 'telemetry=(?!1\s*$)'
    }

    It "leaves --log-level to SentryCLIBaseOptions" -Skip:(!$sentryCLIv4) {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true').CliCalls |
            Should -AnyElementMatch '^info --config-status-json\s+for\b'
    }

    It "doesn't blame the upload for a release creation that failed before it" -Skip:(!$sentryCLIv4) {
        $result = BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:SentryUploadSymbols=true', '-t:CheckSentryCLI;_CreateSentryRelease;UploadDebugInfoToSentry' `
            -stub (NewSentryCLIStub '"type": "token"' 0 'release create')
        $result.CliCalls | Should -AnyElementMatch '^debug-files upload '
        $result.Output | Should -Not -AnyElementMatch 'could not upload debug files'
    }

    It "skips uploads and release creation without failing the build when <reason>" -ForEach ($sentryCLIv4 ? @(
            @{ reason = 'there is no auth token'; infoOutput = '"type": null'; infoExitCode = 0; expected = 'The Sentry CLI is not fully configured' }
            @{ reason = 'the CLI rejects its configuration'; infoOutput = 'Error: Refusing to route requests here'; infoExitCode = 13; expected = 'warning : The Sentry CLI could not read its configuration.*Refusing to route' }
            @{ reason = "the Sentry server can't be reached"; infoOutput = '"type": "token" Failed to get current user: Network error'; infoExitCode = 0; expected = 'warning : The Sentry CLI could not reach the Sentry server' }
        ) : @(
            @{ reason = 'there is no auth token'; infoOutput = 'error: Auth token is required for this request.'; infoExitCode = 1; expected = 'The Sentry CLI is not fully configured' }
            @{ reason = 'the Sentry API request fails'; infoOutput = 'error: API request failed'; infoExitCode = 1; expected = 'warning : Sentry API request failed' }
        )) {
        $result = BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:SentryUploadSymbols=true' -stub (NewSentryCLIStub $infoOutput $infoExitCode)
        $result.Output | Should -AnyElementMatch $expected
        $result.CliCalls | Should -HaveCount 1
        $result.CliCalls | Should -AnyElementMatch '^info\b'
    }
}

Describe 'Sentry CLI download' -Skip:(!$sentryCLIv4) {
    BeforeAll {
        ResetLocalPackages
        DotnetNew 'console' 'download-app' $latestFramework

        $cdn = "$TestDrive/cdn"
        New-Item -ItemType Directory "$cdn/tampered" | Out-Null
        $tampered = [System.IO.MemoryStream]::new()
        $gzip = [System.IO.Compression.GZipStream]::new($tampered, [System.IO.Compression.CompressionMode]::Compress)
        $gzip.Write([byte[]](1..64), 0, 64)
        $gzip.Dispose()
        'darwin-arm64', 'darwin-x64', 'linux-arm64', 'linux-arm64-musl', 'linux-x64', 'linux-x64-musl', 'windows-arm64.exe', 'windows-x64.exe' | ForEach-Object {
            [System.IO.File]::WriteAllBytes("$cdn/tampered/sentry-$_.gz", $tampered.ToArray())
        }
        $cdnServer = Start-Process ($IsWindows ? 'python' : 'python3') -ArgumentList '-m', 'http.server', '8001', '--bind', '127.0.0.1', '--directory', "`"$cdn`"" -PassThru
    }

    AfterAll {
        $cdnServer | Stop-Process -Force
    }

    It "skips uploads without failing the build when <reason>" -ForEach @(
        @{ reason = "the CLI isn't there"; path = 'missing'; expected = 'Failed to download file' }
        @{ reason = "the CLI doesn't match its hash"; path = 'tampered'; expected = 'File hash mismatch' }
    ) {
        $cache = "$TestDrive/$path-cache"
        $output = dotnet build download-app -c Release --nologo --framework $latestFramework `
            /p:SentryUploadSymbols=true /p:_SentryCLIDownloadUrl=http://127.0.0.1:8001/$path /p:_SentryCLICacheDirectory=$cache `
        | ForEach-Object { Write-Host "  $_"; $_ }
        $LASTEXITCODE | Should -Be 0
        $output | Should -AnyElementMatch $expected
        $output | Should -AnyElementMatch 'warning : Could not download the Sentry CLI'
        $output | Should -Not -AnyElementMatch 'Preparing upload to Sentry'
        Get-ChildItem $cache -Recurse -File -ErrorAction SilentlyContinue | Should -BeNullOrEmpty
    }
}

Describe 'Sentry CLI directory' {
    BeforeAll {
        ResetLocalPackages
        DotnetNew 'console' 'cli-directory-app' $latestFramework

        function BuildWithSentryCLIDirectory([string] $file)
        {
            $cliDirectory = "$TestDrive/$file/"
            New-Item -ItemType Directory $cliDirectory -Force | Out-Null
            'not a CLI' | Set-Content "$cliDirectory$file"
            $output = dotnet build cli-directory-app -c Release --nologo --framework $latestFramework `
                /p:SentryUploadSymbols=true /p:SentryCLIDirectory=$cliDirectory `
            | ForEach-Object { Write-Host "  $_"; $_ }
            $LASTEXITCODE | Should -Be 0
            $output | Should -Not -AnyElementMatch 'Preparing upload to Sentry'
            Get-ChildItem $cliDirectory -File | ForEach-Object Name | Should -Be $file
            $output
        }
    }

    It "explains how to get Sentry CLI 3 when SentryCLIDirectory has only Sentry CLI 4" -Skip:$sentryCLIv4 {
        BuildWithSentryCLIDirectory 'sentry-linux-x64' |
            Should -AnyElementMatch 'warning : Could not find Sentry CLI 3 at .*Either put sentry-cli-[A-Za-z0-9_.-]+ from https://github\.com/getsentry/sentry-cli/releases in .*set SentryUseCLIv4 to true'
    }

    It "explains how to get Sentry CLI 4 when SentryCLIDirectory has only Sentry CLI 3" -Skip:(!$sentryCLIv4) {
        BuildWithSentryCLIDirectory 'sentry-cli-Linux-x86_64' |
            Should -AnyElementMatch 'warning : Could not find Sentry CLI [0-9.]+ at .*Either download https://github\.com/getsentry/toolkit/releases/download/cli@[0-9.]+/sentry-[a-z0-9-]+(\.exe)? into '
    }
}

Describe 'Console apps (<framework>) - native AOT publish' -ForEach @(
    foreach ($fw in $currentFrameworks) { @{ framework = $fw } }
) {
    BeforeAll {
        ResetLocalPackages
        DotnetNew 'console' 'console-app' $framework

        # On macOS, only the dwarf is uploaded from dSYM so it has the same name as the actual executable.
        $debugFiles = $IsWindows ? @('console-app.pdb') : $IsLinux ? @('console-app', 'console-app.dbg') : @('console-app')
        $debugFileCount = $IsWindows ? 1 : 2
    }

    BeforeEach {
        Remove-Item "./console-app/bin/Release/$framework/publish" -Recurse -ErrorAction SilentlyContinue
    }

    It "uploads symbols and sources" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $True $True $framework
        $result.ScriptOutput | Should -AnyElementMatch "Preparing upload to Sentry for project 'console-app'"
        UploadedFiles $result | Should -Be @(WithSourceBundle $debugFiles 'console-app')
        if ($sentryCLIv4)
        {
            $result.ScriptOutput | Should -AnyElementMatch "`"filesUploaded`": $($debugFileCount + 1)"
        }
        else
        {
            $result.ScriptOutput | Should -AnyElementMatch "Found $debugFileCount debug information file"
            $result.ScriptOutput | Should -AnyElementMatch 'Resolved source code for 1 debug information file'
        }
    }

    It "uploads symbols without --framework" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $True $False $framework -OmitFrameworkArgument
        $result.ScriptOutput | Should -AnyElementMatch "Preparing upload to Sentry for project 'console-app' \(Release/$framework\): collecting debug symbols from .*/publish/"
        UploadedFiles $result | Should -Be $debugFiles
        $result.ScriptOutput | Should -AnyElementMatch ($sentryCLIv4 ? "`"filesUploaded`": $debugFileCount" : "Found $debugFileCount debug information file")
    }

    It "uploads sources" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $False $True $framework
        $result.ScriptOutput | Should -AnyElementMatch "Preparing upload to Sentry for project 'console-app'"
        UploadedFiles $result | Should -Be @('console-app.src.zip')
    }

    It "warns that sources can't be uploaded when their paths are mapped" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $True $True $framework -Properties '/p:ContinuousIntegrationBuild=true'
        $result.ScriptOutput | Should -AnyElementMatch 'warning SENTRY2001: .* Set DeterministicSourcePaths=false .* See https://docs\.sentry\.io/.*#missing-source-context'
        if (-not $sentryCLIv4)
        {
            $result.ScriptOutput | Should -AnyElementMatch 'source file: /_\d*/.*console-app/Program\.cs'
        }
    }

    It "uploads nothing when disabled" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $False $False $framework
        $result.UploadedDebugFiles() | Should -BeNullOrEmpty
    }
}

Describe 'Console apps (<framework>) - trimmed publish' -ForEach @(
    foreach ($fw in $currentFrameworks) { @{ framework = $fw } }
) {
    BeforeAll {
        ResetLocalPackages
        DotnetNew 'console' 'trimmed-app' $framework
        # The Sentry CLI doesn't bundle sources that the PDB embeds or that Source Link covers
        @'
<Project>
  <PropertyGroup>
    <PublishTrimmed>true</PublishTrimmed>
    <UseCurrentRuntimeIdentifier>true</UseCurrentRuntimeIdentifier>
    <SelfContained>true</SelfContained>
    <EnableSourceLink>false</EnableSourceLink>
    <EmbedUntrackedSources>false</EmbedUntrackedSources>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../trimmed-lib/trimmed-lib.csproj" />
  </ItemGroup>
</Project>
'@ | Set-Content trimmed-app/Directory.Build.props
        'Console.WriteLine(new TrimmedLib().Used());' | Set-Content trimmed-app/Program.cs

        New-Item -ItemType Directory trimmed-lib -Force | Out-Null
        @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>$framework</TargetFramework>
    <EnableSourceLink>false</EnableSourceLink>
    <EmbedUntrackedSources>false</EmbedUntrackedSources>
  </PropertyGroup>
</Project>
"@ | Set-Content trimmed-lib/trimmed-lib.csproj
        'public class TrimmedLib { public int Used() => 1; public int Unused() => 2; }' | Set-Content trimmed-lib/Class1.cs

        function PublishedAssemblies()
        {
            Get-ChildItem "trimmed-app/bin/Release/$framework/*/publish/trimmed-*.dll"
        }
    }

    BeforeEach {
        Remove-Item trimmed-*/bin, trimmed-*/obj -Recurse -Force -ErrorAction SilentlyContinue
    }

    It "uploads symbols and sources that match the published assemblies" {
        $result = RunDotnetWithSentryCLI 'publish' 'trimmed-app' $True $True $framework
        UploadedFiles $result | Should -Be @(WithSourceBundle @('trimmed-app.pdb', 'trimmed-lib.pdb') @('trimmed-app.pdb', 'trimmed-lib.pdb'))
        if (-not $sentryCLIv4)
        {
            $result.ScriptOutput | Should -AnyElementMatch 'Resolved source code for 2 debug information files'
        }
        UploadedPdbsNotMatching $result (PublishedAssemblies) | Should -BeNullOrEmpty
    }

    It "uploads sources that match the published assemblies without publishing them" {
        $result = RunDotnetWithSentryCLI 'publish' 'trimmed-app' $False $True $framework
        UploadedFiles $result | Should -Be @('trimmed-app.src.zip', 'trimmed-lib.src.zip')
        UploadedPdbsNotMatching $result (PublishedAssemblies) | Should -BeNullOrEmpty
        Get-ChildItem "trimmed-app/bin/Release/$framework/*/publish" -Recurse -Filter '*.src.zip' | Should -BeNullOrEmpty
    }

    It "uploads sources that match the published assemblies when PublishDir has no trailing slash" {
        "-p:PublishDir=bin/Release/$framework/custom-publish" | Set-Content trimmed-app/Directory.Build.rsp
        try
        {
            $result = RunDotnetWithSentryCLI 'publish' 'trimmed-app' $False $True $framework
        }
        finally
        {
            Remove-Item trimmed-app/Directory.Build.rsp
        }
        UploadedFiles $result | Should -Be @('trimmed-app.src.zip', 'trimmed-lib.src.zip')
        UploadedPdbsNotMatching $result (Get-ChildItem "trimmed-app/bin/Release/$framework/custom-publish/trimmed-*.dll") | Should -BeNullOrEmpty
    }

    It "uploads the sources it can find when a published PDB's sources are missing" {
        dotnet build trimmed-lib -c Release --nologo /p:GenerateAssemblyInfo=false /p:GenerateTargetFrameworkAttribute=false | ForEach-Object { Write-Host "  $_" }
        $LASTEXITCODE | Should -Be 0
        $libSource = Get-Content trimmed-lib/Class1.cs
        Remove-Item trimmed-lib/Class1.cs
        $env:BuildProjectReferences = 'false'
        try
        {
            $result = RunDotnetWithSentryCLI 'publish' 'trimmed-app' $False $True $framework
        }
        finally
        {
            Remove-Item env:BuildProjectReferences
            $libSource | Set-Content trimmed-lib/Class1.cs
        }
        UploadedFiles $result | Should -Be @('trimmed-app.src.zip')
        if ($sentryCLIv4)
        {
            $result.ScriptOutput | Should -AnyElementMatch 'warning : Sentry CLI could not upload debug files'
        }
    }

    It "uploads symbols that match the published assemblies for a partially trimmed publish without PDBs" {
        $env:TrimMode = 'partial'
        $env:TrimmerRemoveSymbols = 'true'
        try
        {
            $result = RunDotnetWithSentryCLI 'publish' 'trimmed-app' $True $False $framework
        }
        finally
        {
            Remove-Item env:TrimMode, env:TrimmerRemoveSymbols
        }
        UploadedFiles $result | Should -Be @('trimmed-app.pdb', 'trimmed-lib.pdb')
        UploadedPdbsNotMatching $result (PublishedAssemblies) | Should -BeNullOrEmpty
    }

    Context "when the app's PDB isn't published" {
        BeforeAll {
            $env:CopyOutputSymbolsToPublishDirectory = 'false'
        }

        AfterAll {
            Remove-Item env:CopyOutputSymbolsToPublishDirectory
        }

        It "uploads <name> that match the published assemblies" -ForEach @(
            @{ name = 'symbols'; symbols = $True; sources = $False; expected = @('trimmed-app.pdb', 'trimmed-lib.pdb') }
            @{ name = 'symbols and sources'; symbols = $True; sources = $True; expected = @('trimmed-app.pdb', 'trimmed-lib.pdb') }
            @{ name = 'sources'; symbols = $False; sources = $True; expected = @('trimmed-app.src.zip', 'trimmed-lib.src.zip') }
        ) {
            $result = RunDotnetWithSentryCLI 'publish' 'trimmed-app' $symbols $sources $framework
            UploadedFiles $result | Should -Be @(($symbols -and $sources) ? (WithSourceBundle $expected $expected) : $expected)
            UploadedPdbsNotMatching $result (PublishedAssemblies) | Should -BeNullOrEmpty
            # The SDK still publishes the PDBs of referenced projects
            Get-ChildItem "trimmed-app/bin/Release/$framework/*/publish" -Recurse -Include '*.pdb', '*.src.zip' |
                ForEach-Object Name | Should -Be 'trimmed-lib.pdb'
        }

        It "uploads symbols that match the published assemblies when trimming is skipped" {
            $env:RunILLink = 'false'
            try
            {
                $result = RunDotnetWithSentryCLI 'publish' 'trimmed-app' $True $False $framework
            }
            finally
            {
                Remove-Item env:RunILLink
            }
            UploadedFiles $result | Should -Be @('trimmed-app.pdb', 'trimmed-lib.pdb')
            UploadedPdbsNotMatching $result (PublishedAssemblies) | Should -BeNullOrEmpty
        }
    }

    It "uploads symbols that match the build output for a build" {
        $result = RunDotnetWithSentryCLI 'build' 'trimmed-app' $True $False $framework
        UploadedFiles $result | Should -Be @('trimmed-app.pdb', 'trimmed-lib.pdb')
        UploadedPdbsNotMatching $result (Get-ChildItem "trimmed-app/bin/Release/$framework/*/trimmed-*.dll") | Should -BeNullOrEmpty
    }
}

Describe 'macOS apps (<framework>) - native AOT publish' -ForEach @(
    foreach ($fw in $currentFrameworks) { @{ framework = "$fw-macos" } }
) -Skip:(!$IsMacOS) {
    BeforeAll {
        ResetLocalPackages
        $name = 'macos-app'
        DotnetNew 'console' $name ($framework -replace '-macos$')
        (Get-Content $name/$name.csproj) -replace '<TargetFramework>[^<]+</TargetFramework>', "<TargetFramework>$framework</TargetFramework>" | Set-Content $name/$name.csproj
        'AppKit.NSApplication.Init();' | Set-Content $name/Program.cs
        # CI has the Xcode version for the latest framework only
        @'
<Project>
  <PropertyGroup>
    <PublishAot>true</PublishAot>
    <ApplicationId>io.sentry.dotnet.macosapp</ApplicationId>
    <ValidateXcodeVersion>false</ValidateXcodeVersion>
  </PropertyGroup>
</Project>
'@ | Out-File $name/Directory.Build.props

        if (Test-Path env:CI)
        {
            dotnet workload restore $name/$name.csproj | ForEach-Object { Write-Host $_ }
            if ($LASTEXITCODE -ne 0)
            {
                throw "Failed to restore workloads."
            }
        }
    }

    It "uploads the dSYM without --framework" {
        $result = RunDotnetWithSentryCLI 'publish' $name $True $False $framework -OmitFrameworkArgument
        if (-not $sentryCLIv4)
        {
            $result.ScriptOutput | Should -AnyElementMatch "trying to parse dif .*$name\.app\.dSYM/Contents/Resources/DWARF/$name"
        }
        $result.UploadedDebugFiles() | Should -Contain $name
        $result.UploadedDebugFiles() | Should -Not -Contain "$name.pdb"
    }
}
