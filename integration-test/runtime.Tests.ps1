# This file contains test cases for https://pester.dev/
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. $PSScriptRoot/common.ps1

Describe 'Console app NativeAOT (<framework>)' -ForEach @(
    foreach ($fw in $currentFrameworks) { @{ framework = $fw } }
) {
    BeforeAll {
        ResetLocalPackages
        $path = './console-app'
        DotnetNew 'console' $path $framework
        @'
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;

// Initialize the Sentry SDK.  (It is not necessary to dispose it.)
SentrySdk.Init(options =>
{
    options.Dsn = args[0];
    options.Debug = true;
    options.Transport = new FakeTransport();
});
SentrySdk.ConfigureScope(scope => scope.User.Other["plan"] = "pro");

if (args.Length > 1 && args[1] == "CaughtNullReference")
{
    try
    {
        Console.WriteLine(Environment.GetEnvironmentVariable("SENTRY_UNDEFINED_VARIABLE")!.Length);
    }
    catch (NullReferenceException)
    {
        Console.WriteLine("Caught a NullReferenceException");
    }
}
else if (args.Length > 1 && args[1] == "CaughtDivideByZero")
{
    try
    {
        Console.WriteLine(1 / (Environment.GetEnvironmentVariable("SENTRY_UNDEFINED_VARIABLE")?.Length ?? 0));
    }
    catch (DivideByZeroException)
    {
        Console.WriteLine("Caught a DivideByZeroException");
    }
}
else if (args.Length > 1 && args[1] == "FailFast")
{
    Environment.FailFast("Failing fast deliberately");
}
else if (args.Length > 1 && !string.IsNullOrEmpty(args[1]))
{
#pragma warning disable CS0618
    var crashType = (CrashType)Enum.Parse(typeof(CrashType), args[1]);
    SentrySdk.CauseCrash(crashType);
#pragma warning restore CS0618
}

internal class FakeTransport : ITransport
{
    public virtual Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
    {
        envelope.Serialize(Console.OpenStandardOutput(), null);
        return Task.CompletedTask;
    }
}
'@ | Out-File $path/Program.cs

        function getConsoleAppPath()
        {
            if ($IsMacOS)
            {
                $arch = $(uname -m) -eq 'arm64' ? 'arm64' : 'x64'
                return "./console-app/bin/Release/$framework/osx-$arch/publish/console-app"
            }
            elseif ($IsWindows)
            {
                if ("Arm64".Equals([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()))
                {
                    return "./console-app/bin/Release/$framework/win-arm64/publish/console-app.exe"
                }
                else
                {
                    return "./console-app/bin/Release/$framework/win-x64/publish/console-app.exe"
                }
            }
            else
            {
                $musl = (ldd --version 2>&1) -match 'musl'
                $arm64 = "Arm64".Equals([System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString())
                if ($musl -and $arm64)
                {
                    return "./console-app/bin/Release/$framework/linux-musl-arm64/publish/console-app"
                }
                elseif ($arm64)
                {
                    return "./console-app/bin/Release/$framework/linux-arm64/publish/console-app"
                }
                elseif ($musl)
                {
                    return "./console-app/bin/Release/$framework/linux-musl-x64/publish/console-app"
                }
                else
                {
                    return "./console-app/bin/Release/$framework/linux-x64/publish/console-app"
                }
            }
        }

        function publishConsoleApp([bool]$SentryNative = $true)
        {
            dotnet publish console-app `
                -c Release `
                --nologo `
                --framework $framework `
                -p:SentryNative=$($SentryNative.ToString().ToLower()) `
            | ForEach-Object { Write-Host $_ }
            if ($LASTEXITCODE -ne 0)
            {
                throw 'Failed to publish the test app project.'
            }
        }

        function runConsoleApp([bool]$IsAOT = $true, [string]$CrashType = 'Managed', [string]$Dsn = 'http://key@127.0.0.1:9999/123')
        {
            if ($IsAOT)
            {
                $executable = getConsoleAppPath
                If (!(Test-Path $executable))
                {
                    publishConsoleApp
                }
            }
            else
            {
                $executable = "dotnet run --project $path -c Release --framework $framework"
            }
            $executable += " $Dsn $CrashType"
            Write-Host "::group::Executing $executable"
            try
            {
                Invoke-Expression "$executable 2>&1" | ForEach-Object {
                    Write-Host "  $_"
                    $_
                }
            }
            finally
            {
                Write-Host '::endgroup::'
            }
        }
    }

    It 'sends native debug images' {
        runConsoleApp | Should -AnyElementMatch '"debug_meta":{"images":\[{"type":"(pe|elf|macho)","image_addr":"0x[a-f0-9]+","image_size":[0-9]+,"debug_id":"[a-f0-9\-]+"'
    }

    It 'sends stack trace native addresses' {
        runConsoleApp | Should -AnyElementMatch '"stacktrace":{"frames":\[{"image_addr":"0x[a-f0-9]+","instruction_addr":"0x[a-f0-9]+"}'
    }

    It 'publish directory contains expected files' {
        $path = getConsoleAppPath
        Test-Path $path | Should -BeTrue
        $items = Get-ChildItem -Path (Get-Item $path).DirectoryName
        $exeExtension = $IsWindows ? '.exe' : ''
        $debugExtension = $IsWindows ? '.pdb' : $IsMacOS ? '.dSYM' : '.dbg'
        $items | ForEach-Object { $_.Name } | Sort-Object -Unique | Should -Be (@(
                "console-app$exeExtension", "console-app$debugExtension") | Sort-Object -Unique)
    }

    It "'dotnet publish' produces an app that's recognized as AOT by Sentry (SentryNative=<_>)" -ForEach @($false, $true) {
        publishConsoleApp $_
        $output = runConsoleApp
        $output | Should -AnyElementMatch 'This looks like a Native AOT application build.'
        $output | Should -Not -AnyElementMatch 'System.DllNotFoundException: Unable to load (shared library|DLL) ''sentry-native'' or one of its dependencies'
        if ($_)
        {
            $output | Should -AnyElementMatch 'Initializing sentry native'
        }
        else
        {
            $output | Should -Not -AnyElementMatch 'Initializing sentry native'
        }
    }

    It "'dotnet run' produces an app that's recognized as JIT by Sentry" {
        runConsoleApp $false | Should -AnyElementMatch 'This doesn''t look like a Native AOT application build.'
    }

    It 'Produces the expected exception (Managed, AOT=<_>)' -ForEach @($true, $false) {
        runConsoleApp $_ 'Managed' | Should -AnyElementMatch '{"type":"System.ApplicationException","value":"This exception was caused deliberately by SentrySdk.CauseCrash\(CrashType.Managed\)."'
    }

    It 'Produces the expected exception (Native)' {
        # Drop crashes left over by earlier tests
        Remove-Item -Recurse -Force -ErrorAction SilentlyContinue .sentry-native

        # The first run triggers a native error. This error is captured by sentry-native and stored stored for the next run.
        runConsoleApp $true 'Native' | Should -AnyElementMatch 'Triggering a deliberate exception'

        # On the next run, we use a mock Sentry HTTP server to receive the native crash.
        $result = Invoke-SentryServer {
            Param([string]$url)
            runConsoleApp $true '' ($url.Replace('http://', 'http://key@') + '/0')
        }
        $result.HasErrors() | Should -BeFalse
        $result.ScriptOutput | Should -AnyElementMatch "Native SDK reported: 'crashedLastRun': 'True'"
        $type = $IsWindows ? 'EXCEPTION_ACCESS_VIOLATION' : 'SIGSEGV'
        $result.Envelopes() | Should -AnyElementMatch "`"exception`":{`"values`":\[{`"type`":`"$type`""
        $result.Envelopes() | Should -AnyElementMatch '"user":{[^}]*"other":{"plan":"pro"}'
    }

    It 'Produces no spurious native crash (NullReferenceException)' {
        runConsoleApp $true 'CaughtNullReference' | Should -AnyElementMatch 'Caught a NullReferenceException'

        $result = Invoke-SentryServer {
            Param([string]$url)
            runConsoleApp $true '' ($url.Replace('http://', 'http://key@') + '/0')
        }
        $result.HasErrors() | Should -BeFalse
        $result.ScriptOutput | Should -AnyElementMatch "Native SDK reported: 'crashedLastRun': 'False'"
        $result.Envelopes() | Should -Not -AnyElementMatch '"exception":{"values":\[{"type":"(SIGSEGV|EXCEPTION_ACCESS_VIOLATION)"'
    }

    It 'Produces no duplicate native crash (Managed)' {
        runConsoleApp $true 'Managed' | Should -AnyElementMatch '{"type":"System.ApplicationException","value":"This exception was caused deliberately by SentrySdk.CauseCrash\(CrashType.Managed\)."'

        $result = Invoke-SentryServer {
            Param([string]$url)
            runConsoleApp $true '' ($url.Replace('http://', 'http://key@') + '/0')
        }
        $result.HasErrors() | Should -BeFalse
        $result.ScriptOutput | Should -AnyElementMatch "Native SDK reported: 'crashedLastRun': 'False'"
        $result.Envelopes() | Should -Not -AnyElementMatch '"exception":{"values":\[{"type":"(SIGABRT|EXCEPTION_[A-Z_]+)"'
    }

    Context 'native backend' {
        BeforeAll {
            RegisterLocalPackage 'Sentry.Native'
            AddPackageReference $path 'Sentry.Native'
            # The native link doesn't rerun when only the backend's libraries change
            Remove-Item -Recurse -Force -ErrorAction SilentlyContinue "console-app/obj/Release/$framework/*/native"
            publishConsoleApp

            if ($IsWindows)
            {
                # WER ignores crashes in processes that inherit SEM_NOGPFAULTERRORBOX
                $kernel32 = Add-Type -PassThru -Name Kernel32 -Namespace Win32 -MemberDefinition '
                    [DllImport("kernel32.dll")] public static extern uint GetErrorMode();
                    [DllImport("kernel32.dll")] public static extern uint SetErrorMode(uint mode);'
                $kernel32::SetErrorMode($kernel32::GetErrorMode() -band -bnot 0x2) | Out-Null
            }
        }

        It 'publish directory contains expected files (native backend)' {
            $path = getConsoleAppPath
            $items = Get-ChildItem -Path (Get-Item $path).DirectoryName
            $exeExtension = $IsWindows ? '.exe' : ''
            $debugExtension = $IsWindows ? '.pdb' : $IsMacOS ? '.dSYM' : '.dbg'
            $libraryExtension = $IsWindows ? '.dll' : $IsMacOS ? '.dylib' : '.so'
            $expected = @("console-app$exeExtension", "console-app$debugExtension", "sentry-crash$exeExtension", "sentry-crash-transport$libraryExtension")
            if ($IsWindows)
            {
                $expected += 'sentry-wer.dll'
            }
            $items | ForEach-Object { $_.Name } | Sort-Object -Unique | Should -Be ($expected | Sort-Object -Unique)
        }

        It 'Sends the native crash in the crashing run (native backend, AOT=<aot>)' -ForEach @(@{ aot = $true }, @{ aot = $false }) {
            $result = Invoke-SentryServer {
                Param([string]$url)
                runConsoleApp $aot 'Native' ($url.Replace('http://', 'http://key@') + '/0')
            }
            # sentry-server.py can't print the envelope, because its minidump isn't valid UTF-8
            $result.ServerStdOut | Should -AnyElementMatch 'POST /api/0/envelope/'
            $result.ScriptOutput | Should -Not -AnyElementMatch 'crash has been captured'
        }

        It 'Sends the fast-fail crash in the crashing run (native backend)' -Skip:(!$IsWindows) {
            $result = Invoke-SentryServer {
                Param([string]$url)
                runConsoleApp $true 'FailFast' ($url.Replace('http://', 'http://key@') + '/0')
            }
            $result.ScriptOutput | Should -AnyElementMatch 'Process terminated. Failing fast deliberately'
            $result.ServerStdOut | Should -AnyElementMatch 'POST /api/0/envelope/'
        }

        It 'Produces no spurious native crash (NullReferenceException, native backend, AOT=<aot>)' -ForEach @(@{ aot = $true }, @{ aot = $false }) {
            $result = Invoke-SentryServer {
                Param([string]$url)
                runConsoleApp $aot 'CaughtNullReference' ($url.Replace('http://', 'http://key@') + '/0')
            }
            $result.HasErrors() | Should -BeFalse
            $result.ScriptOutput | Should -AnyElementMatch 'Caught a NullReferenceException'
            $result.ServerStdOut | Should -Not -AnyElementMatch 'POST /api/0/envelope/'
        }

        It 'Produces no spurious native crash (DivideByZeroException, native backend, AOT=<aot>)' -ForEach @(@{ aot = $true }, @{ aot = $false }) {
            $result = Invoke-SentryServer {
                Param([string]$url)
                runConsoleApp $aot 'CaughtDivideByZero' ($url.Replace('http://', 'http://key@') + '/0')
            }
            $result.HasErrors() | Should -BeFalse
            $result.ScriptOutput | Should -AnyElementMatch 'Caught a DivideByZeroException'
            $result.ServerStdOut | Should -Not -AnyElementMatch 'POST /api/0/envelope/'
        }

        It 'Produces no native crash for the managed exception (native backend, AOT=<aot>)' -ForEach @(@{ aot = $true }, @{ aot = $false }) {
            $result = Invoke-SentryServer {
                Param([string]$url)
                runConsoleApp $aot 'Managed' ($url.Replace('http://', 'http://key@') + '/0')
            }
            $result.ScriptOutput | Should -AnyElementMatch '{"type":"System.ApplicationException","value":"This exception was caused deliberately by SentrySdk.CauseCrash\(CrashType.Managed\)."'
            $result.ServerStdOut | Should -Not -AnyElementMatch 'POST /api/0/envelope/'
        }
    }
}

# This ensures we don't have a regression for https://github.com/getsentry/sentry-dotnet/issues/2825
Describe 'Console app regression (missing System.Reflection.Metadata)' {
    BeforeAll {
        ResetLocalPackages
    }

    AfterAll {
        Push-Location ./net4-console
        try
        {
            dotnet remove console-app.csproj package Sentry
        }
        finally
        {
            Pop-Location
        }
    }

    It 'Ensure System.Reflection.Metadata is not missing' -Skip:(!$IsWindows) {
        $path = './net4-console'
        Remove-Item -Recurse -Force -Path @("$path/bin", "$path/obj") -ErrorAction SilentlyContinue
        AddPackageReference $path 'Sentry'

        function runConsoleApp()
        {
            $executable = "dotnet run --project $path -c Release"
            Write-Host "::group::Executing $executable"
            try
            {
                Invoke-Expression $executable | ForEach-Object {
                    Write-Host "  $_"
                    $_
                }
            }
            finally
            {
                Write-Host '::endgroup::'
            }
        }

        $output = runConsoleApp
        $output | Should -Not -AnyElementMatch 'Could not load file or assembly.'
        $output | Should -AnyElementMatch '"exception":{"values":\[{"type":"System.ApplicationException","value":"Something happened!"'
    }
}
