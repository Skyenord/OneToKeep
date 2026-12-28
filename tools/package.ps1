# Builds the release files: one zip for each processor type, and a list of SHA-256 checksums.
param([string[]]$Runtime = @('win-x64', 'win-arm64'), [string]$Out = (Join-Path (Split-Path $PSScriptRoot) 'artifacts'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$project = Join-Path $root 'src\OneToKeep.App\OneToKeep.App.csproj'
$dotnetRoot = Split-Path (Get-Command dotnet).Source

foreach ($r in $Runtime) {
    $work = Join-Path $out "build-$r"
    $folder = Join-Path $out "OneToKeep-$version-$r"
    foreach ($old in $work, $folder) { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }
    dotnet publish $project -c Release -r $r -p:PublishSingleFile=true -o $work -v q -clp:NoSummary | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Publishing for $r failed." }

    New-Item -ItemType Directory -Force "$folder\licences" | Out-Null
    Copy-Item "$work\OneToKeep.exe", "$root\LICENSE", "$root\THIRD-PARTY-NOTICES.md" $folder
    (Get-Content "$root\docs\read-me-first.txt" -Raw).Replace('{version}', $version) | Set-Content "$folder\Read me first.txt" -Encoding ascii -NoNewline
    Copy-Item "$dotnetRoot\LICENSE.txt" "$folder\licences\dotnet-LICENSE.txt"
    Copy-Item "$dotnetRoot\ThirdPartyNotices.txt" "$folder\licences\dotnet-ThirdPartyNotices.txt"
    $packages = (dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', ''
    $webview = ([xml](Get-Content $project -Raw)).SelectSingleNode("//PackageReference[@Include='Microsoft.Web.WebView2']").Version
    foreach ($file in 'LICENSE', 'NOTICE') { Copy-Item (Join-Path $packages "microsoft.web.webview2\$webview\$file.txt") "$folder\licences\WebView2-$file.txt" }

    $zip = "$folder.zip"
    if (Test-Path $zip) { Remove-Item $zip }
    # Windows' own tar writes zip files that other systems can open too. Compress-Archive in Windows PowerShell does not.
    & "$env:SystemRoot\System32\tar.exe" -a -c -f $zip -C $out (Split-Path $folder -Leaf)
    if ($LASTEXITCODE -ne 0) { throw "Making $zip failed." }
    Remove-Item $work -Recurse -Force
}

$sums = Get-ChildItem $out -Filter "OneToKeep-$version-*.zip" | Sort-Object Name | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name }
$sums | Set-Content (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii
$sums
