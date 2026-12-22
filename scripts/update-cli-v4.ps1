$file = 'src/Sentry/buildTransitive/Sentry.CLI.proj'
$property = 'SentryCLIVersion'
$repo = 'https://github.com/getsentry/toolkit'

# The CLI shares its repository with other products, so its tags look like cli@4.6.0
$tagPrefix = 'cli@'
$action, $tag = $args
$result = . "$PSScriptRoot/update-project-xml.ps1" $action ("$tag" -replace "^$tagPrefix", '')
"$action" -eq "get-version" ? "$tagPrefix$result" : $result

if ("$action" -eq "set-version")
{
    $specUrl = "https://release-registry.services.sentry.io/apps/sentry-cli/$value";
    Write-Host "Loading $specUrl"
    $spec = (Invoke-WebRequest -Uri $specUrl).Content | ConvertFrom-Json

    $content = Get-Content $file
    Select-Xml -Path $file -XPath 'Project/ItemGroup/SentryCLIDownload' | ForEach-Object {
        $cliFile = $_.Node.Attributes.GetNamedItem('Include').Value
        $oldHash = $_.Node.Attributes.GetNamedItem('FileHash').Value
        if ("$cliFile" -eq "")
        {
            throw "$file - Failed to read 'Include' attribute on 'SentryCLIDownload'"
        }
        if ("$oldHash" -eq "")
        {
            throw "$file - Failed to read 'FileHash' attribute on 'SentryCLIDownload'"
        }
        $newHash = $spec.files."$cliFile".checksums.'sha256-hex'
        Write-Host "Updating hash for $cliFile from $oldHash to $newHash"
        $content = $content.Replace($oldHash, $newHash)
    }
    $content | Out-File $file
}
