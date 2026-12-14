Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$analyzerVersion = '1.25.0'

if (-not (Get-Module -ListAvailable -Name PSScriptAnalyzer | Where-Object Version -EQ $analyzerVersion))
{
    Install-Module -Name PSScriptAnalyzer -RequiredVersion $analyzerVersion -Scope CurrentUser -Force
}
Import-Module PSScriptAnalyzer -RequiredVersion $analyzerVersion

if (-not (Get-Command shfmt -ErrorAction SilentlyContinue))
{
    throw 'shfmt is not installed. See https://github.com/mvdan/sh#shfmt'
}

Push-Location $repoRoot
try
{
    $powershellScripts = git ls-files '*.ps1' '*.psm1' '*.psd1' ':!modules'
    foreach ($script in $powershellScripts)
    {
        $original = [IO.File]::ReadAllText($script)
        $formatted = Invoke-Formatter -ScriptDefinition $original -Settings CodeFormattingAllman
        if ($formatted -cne $original)
        {
            Write-Host "Formatted $script"
            [IO.File]::WriteAllText($script, $formatted)
        }
    }

    $shellScripts = git ls-files '*.sh' '.githooks/*' ':!modules'
    shfmt --write --list $shellScripts
    if ($LASTEXITCODE -ne 0)
    {
        throw "shfmt failed with exit code $LASTEXITCODE"
    }
}
finally
{
    Pop-Location
}
