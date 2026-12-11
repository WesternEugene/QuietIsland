param([bool]$SelfContained = $true, [switch]$SkipTests, [switch]$Diagnose, [switch]$Quick, [string]$Checks)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$islandDotnet = Join-Path $PSScriptRoot '.tools\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $islandDotnet)) {
    $installedSdk = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($installedSdk -and (& $installedSdk.Source --list-sdks | Select-String '^10\.')) { $islandDotnet = $installedSdk.Source }
    else {
        New-Item -ItemType Directory -Force -Path '.tools' | Out-Null
        Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile '.tools\dotnet-install.ps1'
        & '.\.tools\dotnet-install.ps1' -Channel '10.0' -InstallDir (Join-Path $PSScriptRoot '.tools\dotnet') -NoPath
        if ($LASTEXITCODE -ne 0) { throw 'Не удалось установить локальный .NET SDK.' }
    }
}
# -Quick: only unit tests, no publish. -Checks <filter>: unit tests plus the desktop
# checks whose names contain the filter, no publish. A full build runs everything.
if ($Quick -or $Checks) {
    & $islandDotnet test 'tests\QuietIsland.Tests\QuietIsland.Tests.csproj' -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Тесты .NET не прошли.' }
    if ($Checks) {
        $env:QUIET_ISLAND_CHECK_FILTER = $Checks
        try { & $islandDotnet run --project 'tests\QuietIsland.DesktopChecks\QuietIsland.DesktopChecks.csproj' -c Release --no-launch-profile }
        finally { Remove-Item Env:QUIET_ISLAND_CHECK_FILTER -ErrorAction SilentlyContinue }
        if ($LASTEXITCODE -ne 0) { throw 'Проверки не прошли.' }
    }
    return
}
if (-not $SkipTests) {
    & $islandDotnet test 'tests\QuietIsland.Tests\QuietIsland.Tests.csproj' -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'Тесты .NET не прошли.' }
    & $islandDotnet run --project 'tests\QuietIsland.DesktopChecks\QuietIsland.DesktopChecks.csproj' -c Release --no-launch-profile
    if ($LASTEXITCODE -ne 0) { throw 'Проверки поиска и погоды не прошли.' }
    if (Get-Command node -ErrorAction SilentlyContinue) { node --test 'integrations\protocol.test.mjs'; if ($LASTEXITCODE -ne 0) { throw 'Тесты интеграций не прошли.' } }
}
# Publish only into this generated directory. Reusing it leaves removed dependencies
# (or an entire previous self-contained runtime) in the next distribution.
$islandArtifactsRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'artifacts'))
$islandPublishDirectory = [IO.Path]::GetFullPath((Join-Path $islandArtifactsRoot 'QuietIsland'))
if ($islandPublishDirectory -ne (Join-Path $islandArtifactsRoot 'QuietIsland') -or
    -not $islandPublishDirectory.StartsWith($islandArtifactsRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Некорректный путь каталога сборки.' }
foreach ($islandGeneratedPath in @($islandArtifactsRoot, $islandPublishDirectory)) {
    if ((Test-Path -LiteralPath $islandGeneratedPath) -and ((Get-Item -LiteralPath $islandGeneratedPath -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Каталог сборки не должен быть ссылкой или точкой соединения.' }
}
if (Test-Path -LiteralPath $islandPublishDirectory) { Remove-Item -LiteralPath $islandPublishDirectory -Recurse -Force }
& $islandDotnet publish 'src\QuietIsland\QuietIsland.csproj' -c Release -r win-x64 --self-contained $SelfContained.ToString().ToLowerInvariant() -o $islandPublishDirectory --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Сборка не прошла.' }
$previewDirectory = Join-Path $islandArtifactsRoot 'installer-preview'
$previewArguments = @('--render-installer-preview', ('"' + $previewDirectory + '"'))
if ($SelfContained) {
    $previewProgram = Join-Path $islandPublishDirectory 'QuietIsland.exe'
}
else {
    $previewProgram = $islandDotnet
    $previewArguments = @('exec', ('"' + (Join-Path $islandPublishDirectory 'QuietIsland.dll') + '"')) + $previewArguments
}
$previewProcess = Start-Process -FilePath $previewProgram -ArgumentList $previewArguments -WindowStyle Hidden -PassThru
if (-not $previewProcess.WaitForExit(45000)) {
    $previewProcess.Kill()
    throw 'Не удалось дождаться отрисовки превью установщика.'
}
if ($previewProcess.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $previewDirectory 'QuietIslandPreview-FF8B81.png') -PathType Leaf)) {
    throw 'Не удалось отрисовать превью установщика.'
}
Copy-Item -LiteralPath 'README.md','CHANGELOG.md','THIRD_PARTY_NOTICES.md' -Destination 'artifacts\QuietIsland'
Copy-Item -LiteralPath 'integrations' -Destination 'artifacts\QuietIsland' -Recurse -Force
Copy-Item -LiteralPath 'docs' -Destination 'artifacts\QuietIsland' -Recurse -Force
# Packaging dependencies are build inputs, not application content.
$islandManifestTarget = Join-Path $islandPublishDirectory 'packaging'
New-Item -ItemType Directory -Force -Path $islandManifestTarget | Out-Null
Copy-Item -LiteralPath 'packaging\AppxManifest.xml','packaging\Assets' -Destination $islandManifestTarget -Recurse -Force
$islandBundledEncoder = Join-Path $PSScriptRoot 'packaging\dependencies\ffmpeg'
if (Test-Path -LiteralPath (Join-Path $islandBundledEncoder 'ffmpeg.exe')) {
    $islandEncoderTarget = Join-Path $PSScriptRoot 'artifacts\QuietIsland\tools\ffmpeg'
    New-Item -ItemType Directory -Force -Path $islandEncoderTarget | Out-Null
    Copy-Item -LiteralPath (Join-Path $islandBundledEncoder 'ffmpeg.exe') -Destination $islandEncoderTarget
    Get-ChildItem -LiteralPath $islandBundledEncoder -File | Where-Object { $_.Name -like 'LICENSE*' -or $_.Name -like 'COPYING*' } | Copy-Item -Destination $islandEncoderTarget
}
if ($Diagnose) {
    $islandReport = Join-Path $PSScriptRoot 'artifacts\diagnostics.json'
    $islandCheck = Start-Process -FilePath (Join-Path $PSScriptRoot 'artifacts\QuietIsland\QuietIsland.exe') -ArgumentList @('--diagnostics','--render','--ui-checks','--motion-checks',('"' + $islandReport + '"')) -WindowStyle Hidden -PassThru
    if (-not $islandCheck.WaitForExit(55000)) { throw 'Диагностика не завершилась за 55 секунд.' }
    if ($islandCheck.ExitCode -ne 0) { throw 'Диагностика завершилась с ошибкой.' }
    $report = Get-Content -LiteralPath $islandReport -Raw | ConvertFrom-Json
    $islandFailedUi = @($report.uiRegressions.PSObject.Properties | Where-Object { $_.Value -ne $true })
    if ($islandFailedUi.Count -gt 0) { throw ('Проверки интерфейса не прошли: ' + ($islandFailedUi.Name -join ', ')) }
    $islandFailedWorkflows = @($report.desktopWorkflows.PSObject.Properties | Where-Object { $_.Value -ne $true })
    if (-not $report.desktopWorkflows -or $islandFailedWorkflows.Count -gt 0) { throw ('Проверки рабочих сценариев не прошли: ' + ($islandFailedWorkflows.Name -join ', ')) }
    $islandFailedInteractions = @($report.interactionWorkflows.PSObject.Properties | Where-Object { $_.Value -ne $true })
    if (-not $report.interactionWorkflows -or $islandFailedInteractions.Count -gt 0) { throw ('Проверки ярлыков, таймера и буфера не прошли: ' + ($islandFailedInteractions.Name -join ', ')) }
    $islandMotionChecks = @('softwareRendering','compactUsesSmallerSurface','stableNativeBounds','noLayoutPerAnimationFrame','transparentBoundsPassThrough','visibleNotchReceivesInput','compactTextStaysInsideSurface','reversalKeepsPanelContent','layoutChangeAnimates','capsOnAnimates','capsOffAnimates','inputAnimationsSettle')
    $islandFailedMotion = @($islandMotionChecks | Where-Object { $report.motion.$_ -ne $true })
    if ($islandFailedMotion.Count -gt 0) { throw ('Проверки движения не прошли: ' + ($islandFailedMotion -join ', ')) }
    $islandMusicChecks = @('playingDetected','pauseDetected','waveMovesWhilePlaying','silenceStaysStill','amplitudeFollowsAudio','spectrumFollowsAudio','staleAudioExpires','coverDetected','lowerCornersReact','animationStops')
    $islandFailedMusic = @($islandMusicChecks | Where-Object { $report.musicLifecycle.$_ -ne $true })
    if ($islandFailedMusic.Count -gt 0) { throw ('Проверки музыки не прошли: ' + ($islandFailedMusic -join ', ')) }
    if (-not ($report.everything.found -and $report.ocr.passed -and $report.qr.passed -and $report.bridge.started -and $report.bridge.rejectsUnauthenticated -and $report.bridge.explicitDenial -and $report.aiProtocol.payloadValid -and $report.aiProtocol.streamedAnswer -and $report.uiRegressions.pillHitArea -and $report.uiRegressions.aiDropPreserved -and $report.uiRegressions.hiddenTimerFires -and $report.recordingMux.fullVideoPreserved -and $report.musicLifecycle.playingDetected -and $report.musicLifecycle.waveMovesWhilePlaying -and $report.musicLifecycle.animationStops)) { throw 'Один из основных интеграционных тестов не прошёл. См. artifacts/diagnostics.json.' }
}
$islandPublishedSize = (Get-ChildItem -LiteralPath $islandPublishDirectory -File -Recurse | Measure-Object -Property Length -Sum).Sum
Write-Output ('Готово: artifacts\QuietIsland\QuietIsland.exe · {0:N1} МБ' -f ($islandPublishedSize / 1MB))
