$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    New-Item -ItemType Directory -Force -Path 'target\claw-tests' | Out-Null
    & $compiler /nologo /platform:x64 /warnaserror /r:System.Management.dll /r:System.Web.Extensions.dll /main:ClawTests /out:target\claw-tests\Tests.exe claw\*.cs tests\ClawTests.cs
    if ($LASTEXITCODE) { throw 'Claw test build failed' }
    & '.\target\claw-tests\Tests.exe'
    if ($LASTEXITCODE) { throw 'Claw tests failed' }
} finally {
    Pop-Location
}
