param(
    [string]$Version = "0.0.1",
    [string]$Rid = "win-x64",
    [string]$OutputDir = "./velopack-releases",
    [string]$PublishDir = "./output/win-x64"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
        throw "Velopack CLI (vpk) is not installed. Install it with: dotnet tool install -g vpk --version 1.2.161"
    }

    if (Test-Path $PublishDir) {
        Remove-Item -Recurse -Force $PublishDir
    }

    Write-Host "Publishing DrTinyPaws.Desktop v$Version ($Rid)..."
    dotnet publish DrTinyPaws.Desktop/DrTinyPaws.Desktop.csproj `
        -c Release `
        -r $Rid `
        /p:Version=$Version `
        /p:DebugType=none `
        /p:DebugSymbols=false `
        -o $PublishDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    Remove-Item (Join-Path $PublishDir "*.pdb") -Force -ErrorAction SilentlyContinue

    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    Write-Host "Packing Velopack release v$Version into $OutputDir..."
    vpk pack `
        --packId DrTinyPaws.Desktop `
        --packTitle "DrTinyPaws" `
        --packVersion $Version `
        --packDir $PublishDir `
        --mainExe DrTinyPaws.Desktop.exe `
        --icon DrTinyPaws/Assets/drtinypaws.ico `
        --runtime $Rid `
        --outputDir $OutputDir

    if ($LASTEXITCODE -ne 0) {
        throw "vpk pack failed with exit code $LASTEXITCODE"
    }

    Write-Host "Done. Generated assets in ${OutputDir}:"
    Get-ChildItem $OutputDir | Select-Object Name, Length | Format-Table
}
finally {
    Pop-Location
}
