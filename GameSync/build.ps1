[CmdletBinding()]
param(
    [switch]$DesktopTests,
    [switch]$Measure,
    [switch]$Million
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    function Invoke-BuildStep {
        param([string]$Program,[string[]]$Arguments)
        & $Program @Arguments
        if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)" }
    }
    $hash = (Get-FileHash -Algorithm SHA256 App/tessdata/eng.traineddata).Hash
    if ($hash -ne '7D4322BD2A7749724879683FC3912CB542F19906C83BCC1A52132556427170B2') {
        throw 'Unexpected English OCR model'
    }
    Invoke-BuildStep dotnet @('restore','GameSync.slnx','-r','win-x64','--locked-mode')
    Invoke-BuildStep dotnet @('build','GameSync.slnx','--no-restore','-c','Release')
    $tests = @('unit')
    if ($Million) { $tests += 'million' }
    Invoke-BuildStep '.\Tests\bin\Release\net10.0-windows\win-x64\Tests.exe' $tests

    $out = Join-Path $PSScriptRoot 'out'
    $publish = Join-Path $out 'win-x64'
    $package = Join-Path $out 'GameSync-win-x64.zip'
    $stage = Join-Path $out ('stage-' + [guid]::NewGuid().ToString('N'))
    $options = @('-c','Release','-r','win-x64','--self-contained','true','--no-restore','-p:DebugType=None','-p:DebugSymbols=false')
    Invoke-BuildStep dotnet (@('publish','App/GameSync.csproj') + $options + @('-o',$stage))
    foreach ($name in 'GameSync.exe','coreclr.dll','tesseract55.dll','leptonica-1.87.0.dll','msvcp140.dll','vcruntime140.dll','vcruntime140_1.dll','tessdata/eng.traineddata','e_sqlite3.dll','Instructions.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $stage $name))) { throw "Missing runtime file $name" }
    }
    Copy-Item -LiteralPath README.md -Destination $stage
    Copy-Item -LiteralPath Examples -Recurse -Destination $stage
    if ($DesktopTests -or $Measure) {
        $harness = Join-Path $out 'harness'
        Invoke-BuildStep dotnet (@('publish','Tests/Tests.csproj') + $options + @('-o',$harness))
        $isolated = Join-Path $out ('probe-' + [guid]::NewGuid().ToString('N'))
        Copy-Item -LiteralPath $stage -Recurse -Destination $isolated
        Get-ChildItem -LiteralPath $harness -Filter 'Tests.*' | Copy-Item -Destination $isolated
        $cases = @('unit','ui','desktop')
        if ($Measure) { $cases += 'measure' }
        Push-Location $isolated
        try { Invoke-BuildStep '.\Tests.exe' $cases }
        finally { Pop-Location }
        Write-Output "Probe and test-only renderings in $isolated"
    }
    if (Test-Path -LiteralPath $publish) {
        $prior = Join-Path $out ('previous-' + [guid]::NewGuid().ToString('N'))
        Rename-Item -LiteralPath $publish -NewName (Split-Path $prior -Leaf)
    }
    Rename-Item -LiteralPath $stage -NewName 'win-x64'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $out ('GameSync-' + [guid]::NewGuid().ToString('N') + '.zip')
    [IO.Compression.ZipFile]::CreateFromDirectory($publish,$zip)
    Move-Item -LiteralPath $zip -Destination $package -Force
    Get-FileHash -Algorithm SHA256 $package | Format-List
}
finally { Pop-Location }
