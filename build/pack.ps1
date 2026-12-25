<#
  Builds the Windows release: a self-contained app, Setup.exe, a portable zip and the update files.
  Example: ./build/pack.ps1 -Version 0.1.0
  Output:  artifacts/publish/Revise.exe and artifacts/release/
#>
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[\w.]+)?$')][string]$Version, [string]$Output = "artifacts/release", [string]$Notes = "", [string]$SignParams = "")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot; Set-Location $root
$pub = "artifacts/publish"
if (Test-Path $pub) { Remove-Item -Recurse -Force $pub }
dotnet publish src/Revision.App/Revision.App.csproj -c Release -r win-x64 --self-contained true -p:Version=$Version -p:DebugType=none -p:PublishReadyToRun=true -o $pub --nologo -v q
if ($LASTEXITCODE) { throw "Publish failed." }
$private = Get-ChildItem $pub -Recurse -Include *.pdf, .env, "local-*.revpack", appsettings.local.json
if ($private) { throw "Private files are in the build output: $($private.Name -join ', ')" }
$text = Get-Content "$pub/appsettings.json" -Raw
if ($text -match 'service_role|sb_secret_|AIza|AQ\.') { throw "appsettings.json contains a secret." }
dotnet tool restore | Out-Null
$a = @("pack", "--packId", "ReviseALevel", "--packTitle", "Revise", "--packAuthors", "Revision Group", "--packVersion", $Version, "--packDir", $pub, "--mainExe", "Revise.exe", "--icon", "src/Revision.App/Assets/app.ico", "--outputDir", $Output, "--runtime", "win-x64")
if ($Notes) { $f = New-TemporaryFile; Set-Content $f $Notes -Encoding utf8; $a += @("--releaseNotes", $f) }
if ($SignParams) { $a += @("--signParams", $SignParams) }
dotnet vpk @a
if ($LASTEXITCODE) { throw "Packaging failed." }
Get-ChildItem $Output | Select-Object Name, @{n = "MB"; e = { [math]::Round($_.Length / 1MB, 1) } }
