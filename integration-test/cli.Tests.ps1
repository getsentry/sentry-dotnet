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
        UploadedFiles $result | Should -Be @('<debug-id>.src.zip', 'console-app.pdb')
    }

    It "uploads symbols" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $True $False $framework
        UploadedFiles $result | Should -Be @('console-app.pdb')
    }

    It "uploads sources" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $False $True $framework
        UploadedFiles $result | Should -Be @('console-app.src.zip')
    }

    It "uploads nothing when disabled" {
        $result = RunDotnetWithSentryCLI 'build' 'console-app' $False $False $framework
        $result.UploadedDebugFiles() | Should -BeNullOrEmpty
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

        function NewSentryCLIStub([string] $infoOutput, [int] $infoExitCode = 0)
        {
            if ($IsWindows)
            {
                $stub = Join-Path $PSScriptRoot 'release-app' 'sentry-cli.cmd'
                "@echo %* for %SENTRY_ORG%/%SENTRY_PROJECT% >> `"$cliLog`"`n@if `"%1`"==`"info`" (echo $infoOutput& exit $infoExitCode)" | Set-Content $stub
            }
            else
            {
                $stub = Join-Path $PSScriptRoot 'release-app' 'sentry-cli.sh'
                "#!/bin/sh`necho `"`$* for `$SENTRY_ORG/`$SENTRY_PROJECT`" >> `"$cliLog`"`nif [ `"`$1`" = info ]; then echo '$infoOutput'; exit $infoExitCode; fi" | Set-Content $stub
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
    }

    It "creates a release named after the informational version" {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true').CliCalls |
            Should -AnyElementMatch '^release create release-app@1\.2\.3\+abcdef\s+for org/project\s*$'
    }

    It "creates a release when MSBuild can't load the type of another assembly attribute" {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:UserSecretsId=sentry-test').CliCalls |
            Should -AnyElementMatch '^release create release-app@1\.2\.3\+abcdef\s+for org/project\s*$'
    }

    It "creates a release named after the assembly version when there's no informational version" {
        $result = BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:GenerateAssemblyInformationalVersionAttribute=false', '/p:FileVersion=7.7.7.7'
        $result.CliCalls | Should -AnyElementMatch '^release create release-app@1\.0\.0\.0\s+for org/project\s*$'
        $result.Output | Should -Not -AnyElementMatch 'may report .* at runtime'
    }

    It "creates a release named after a hand-written informational version that matches the file version" {
        $result = BuildWithSentryCLIStub @('/p:SentryCreateRelease=true', '/p:GenerateAssemblyInformationalVersionAttribute=false', '/p:FileVersion=7.7.7.7') `
            -extraSource '[assembly: System.Reflection.AssemblyInformationalVersion("7.7.7.7")]'
        $result.CliCalls | Should -AnyElementMatch '^release create release-app@7\.7\.7\.7\s+for org/project\s*$'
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
            $result.CliCalls | Should -AnyElementMatch '^release create release-app@7\.7\.7\.7\s+for org/project\s*$'
            $result.Output | Should -AnyElementMatch 'may report 1\.0\.0\.0 at runtime'
        }
        else
        {
            $result.CliCalls | Should -AnyElementMatch '^release create release-app@1\.0\.0\.0\s+for org/project\s*$'
        }
    }

    It "creates a release named after an informational version that matches the file version" {
        (BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:InformationalVersion=7.7.7.7', '/p:FileVersion=7.7.7.7').CliCalls |
            Should -AnyElementMatch '^release create release-app@7\.7\.7\.7\s+for org/project\s*$'
    }

    It "creates a release and sets commits when only SentrySetCommits is enabled" {
        $calls = (BuildWithSentryCLIStub '/p:SentrySetCommits=true').CliCalls
        $calls | Should -AnyElementMatch '^release create release-app@1\.2\.3\+abcdef\s+for org/project\s*$'
        $calls | Should -AnyElementMatch '^release set-commits --auto release-app@1\.2\.3\+abcdef\s+for org/project\s*$'
    }

    It "uses the organization from .sentryclirc when <reason>" -ForEach @(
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
                Should -AnyElementMatch "^release create release-app@1\.2\.3\+abcdef\s+for $expected/project\s*$"
        }
        finally
        {
            Remove-Item $config -Force
        }
    }

    It "uploads the sources after Sentry has processed the symbols (options: '<options>')" -ForEach @(
        @{ options = ''; symbolsWait = '--wait'; sourcesWait = '--no-wait' }
        @{ options = '--wait=60'; symbolsWait = '--wait=60'; sourcesWait = '--wait=60' }
        @{ options = '--no-wait'; symbolsWait = '--no-wait'; sourcesWait = '--no-wait' }
    ) {
        $linked = "./release-app/obj/Release/$framework/linked"
        New-Item -ItemType Directory $linked -Force | Out-Null
        'pdb' | Set-Content "$linked/release-app.pdb"
        try
        {
            $calls = (BuildWithSentryCLIStub '/p:SentryUploadSymbols=true', '/p:SentryUploadSources=true', "/p:SentryCLIUploadOptions=$options").CliCalls
        }
        finally
        {
            Remove-Item $linked -Recurse -Force
        }
        $uploads = @($calls -match '^debug-files upload ' -replace '\\', '/' -replace '\s+', ' ' -replace ' for org/project ?$')
        $uploads | Should -Be @(
            "debug-files upload $symbolsWait -t pdb -t portablepdb bin/Release/$framework/"
            "debug-files upload $symbolsWait -t pdb -t portablepdb obj/Release/$framework/linked/release-app.pdb"
            "debug-files upload $sourcesWait --include-sources -t pdb -t portablepdb bin/Release/$framework/"
            "debug-files upload $sourcesWait --include-sources -t pdb -t portablepdb obj/Release/$framework/linked/release-app.pdb"
        )
    }

    It "skips uploads and release creation without failing the build when <reason>" -ForEach @(
        @{ reason = 'there is no auth token'; infoOutput = '"type": null'; infoExitCode = 0; expected = 'The Sentry CLI is not fully configured' }
        @{ reason = 'the CLI rejects its configuration'; infoOutput = 'Error: Refusing to route requests here'; infoExitCode = 13; expected = 'warning : The Sentry CLI could not read its configuration.*Refusing to route' }
    ) {
        $result = BuildWithSentryCLIStub '/p:SentryCreateRelease=true', '/p:SentryUploadSymbols=true' -stub (NewSentryCLIStub $infoOutput $infoExitCode)
        $result.Output | Should -AnyElementMatch $expected
        $result.CliCalls | Should -HaveCount 1
        $result.CliCalls | Should -AnyElementMatch '^info\b'
    }
}

Describe 'Sentry CLI download' {
    BeforeAll {
        ResetLocalPackages
        DotnetNew 'console' 'download-app' $latestFramework

        $cdn = "$TestDrive/cdn"
        New-Item -ItemType Directory "$cdn/tampered" | Out-Null
        'darwin-arm64', 'darwin-x64', 'linux-arm64', 'linux-arm64-musl', 'linux-x64', 'linux-x64-musl', 'windows-arm64.exe', 'windows-x64.exe' | ForEach-Object {
            'tampered' | Set-Content "$cdn/tampered/sentry-$_.gz"
        }
        $cdnServer = Start-Process python3 -ArgumentList '-m', 'http.server', '8001', '--bind', '127.0.0.1', '--directory', "`"$cdn`"" -PassThru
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
        UploadedFiles $result | Should -Be (@('<debug-id>.src.zip') + $debugFiles)
        $result.ScriptOutput | Should -AnyElementMatch "`"filesUploaded`": $($debugFileCount + 1)"
    }

    It "uploads symbols without --framework" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $True $False $framework -OmitFrameworkArgument
        $result.ScriptOutput | Should -AnyElementMatch "Preparing upload to Sentry for project 'console-app' \(Release/$framework\): collecting debug symbols from .*/publish/"
        UploadedFiles $result | Should -Be $debugFiles
        $result.ScriptOutput | Should -AnyElementMatch "`"filesUploaded`": $debugFileCount"
    }

    It "uploads sources" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $False $True $framework
        $result.ScriptOutput | Should -AnyElementMatch "Preparing upload to Sentry for project 'console-app'"
        UploadedFiles $result | Should -Be @('console-app.src.zip')
    }

    It "uploads nothing when disabled" {
        $result = RunDotnetWithSentryCLI 'publish' 'console-app' $False $False $framework
        $result.UploadedDebugFiles() | Should -BeNullOrEmpty
    }
}
