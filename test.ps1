$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Native icon tests require Windows.' }
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$testDirectory = Join-Path $PSScriptRoot 'artifacts\tests'
New-Item -ItemType Directory -Path $testDirectory -Force | Out-Null
$coreTests = Join-Path $testDirectory 'Quiet.Tests.exe'
& $compiler /nologo /utf8output /codepage:65001 /warnaserror+ /target:exe "/out:$coreTests" (Join-Path $PSScriptRoot 'src\QuietCore.cs') (Join-Path $PSScriptRoot 'src\QuietWords.cs') (Join-Path $PSScriptRoot 'tests\QuietTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Control tests failed to compile.' }
& $coreTests
if ($LASTEXITCODE -ne 0) { throw 'Control tests failed.' }
$displayTests = Join-Path $testDirectory 'Display.Tests.exe'
& $compiler /nologo /utf8output /codepage:65001 /warnaserror+ /target:exe /r:System.Management.dll "/out:$displayTests" (Join-Path $PSScriptRoot 'src\QuietDisplay.cs') (Join-Path $PSScriptRoot 'tests\DisplayTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Display tests failed to compile.' }
& $displayTests
if ($LASTEXITCODE -ne 0) { throw 'Display tests failed.' }
$nativeTests = Join-Path $testDirectory 'NativeIconTests.exe'
& $compiler /nologo /utf8output /codepage:65001 /warnaserror+ /target:exe /r:System.Drawing.dll "/out:$nativeTests" (Join-Path $PSScriptRoot 'tests\NativeIconTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Native icon tests failed to compile.' }
& $nativeTests (Join-Path $PSScriptRoot 'assets\app.ico') $testDirectory
if ($LASTEXITCODE -ne 0) { throw 'Native icon transparency tests failed.' }
# Opens every page off screen with sample data; three parts run at the same time.
$uiTests = Join-Path $testDirectory 'Ui.Tests.exe'
$sourceDirectory = Join-Path $PSScriptRoot 'src'
$uiSources = @('QuietCore.cs','QuietWords.cs','QuietHardware.cs','QuietRecovery.cs','QuietDisplay.cs','QuietDashboard.cs','QuietApp.cs') | ForEach-Object { Join-Path $sourceDirectory $_ }
$uiManifest = Join-Path $sourceDirectory 'app.manifest'
$uiIcon = Join-Path $PSScriptRoot 'assets\app.ico'
& $compiler /nologo /utf8output /codepage:65001 /warnaserror+ /target:exe /platform:x64 /main:UiTests /r:System.dll /r:System.Core.dll /r:System.Management.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "/win32manifest:$uiManifest" "/win32icon:$uiIcon" "/out:$uiTests" $uiSources (Join-Path $PSScriptRoot 'tests\UiTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Page tests failed to compile.' }
$startupTests = Join-Path $testDirectory 'Startup.Tests.exe'
& $compiler /nologo /utf8output /codepage:65001 /warnaserror+ /target:exe /platform:x64 /main:StartupTests /r:System.dll /r:System.Core.dll /r:System.Management.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$startupTests" $uiSources (Join-Path $PSScriptRoot 'tests\StartupTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Start-up tests failed to compile.' }
& $startupTests
if ($LASTEXITCODE -ne 0) { throw 'Start-up tests failed.' }
$uiRuns = foreach ($part in 1..3) {
    $log = Join-Path $testDirectory "ui-$part.txt"
    $process = Start-Process -FilePath $uiTests -ArgumentList "`"$sourceDirectory`" - $part/3" -NoNewWindow -PassThru -RedirectStandardOutput $log
    $null = $process.Handle
    @{ Process = $process; Log = $log }
}
$uiFailed = $false
foreach ($run in $uiRuns) {
    if (-not $run.Process.WaitForExit(120000)) { $run.Process.Kill(); $uiFailed = $true }
    elseif ($run.Process.ExitCode -ne 0) { $uiFailed = $true }
    Get-Content -LiteralPath $run.Log
}
if ($uiFailed) { throw 'Page tests failed.' }
Write-Output 'All control, start-up, display, icon and page tests passed. No fan or brightness commands were sent.'
