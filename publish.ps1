param(
    [string]$Version = "",
    [string]$GPoseCamVersion = "",
    [string]$AutoRollVersion = "",
    [string]$EorzeaArcadeVersion = "",
    [string]$EorzeaAdventureVersion = "",
    [switch]$Push
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

if (-not [string]::IsNullOrWhiteSpace($Version) -and [string]::IsNullOrWhiteSpace($GPoseCamVersion)) {
    $GPoseCamVersion = $Version
}

$dotnet = "D:\Dev\dotnet10\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    throw "未找到 .NET 10 SDK：$dotnet"
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)
$env:NUGET_PACKAGES = "D:\Dev\nuget-cache"
$env:DOTNET_CLI_HOME = "D:\Dev\dotnet-home"
$releaseTag = "rel-" + (Get-Date -Format "yyyyMMdd-HHmmss")

$hooksRoot = Join-Path $env:AppData "XIVLauncherCN\addon\Hooks"
$latestHooks = $null
if (Test-Path $hooksRoot) {
    $latestHooksDir = Get-ChildItem $hooksRoot -Directory |
        Where-Object { $_.Name -ne "dev" -and (Test-Path (Join-Path $_.FullName "Dalamud.dll")) } |
        Sort-Object Name -Descending |
        Select-Object -First 1
    if ($latestHooksDir) {
        $latestHooks = ($latestHooksDir.FullName.TrimEnd('\') -replace '\\', '/') + '/'
        Write-Host "[publish] 检测到最新 Dalamud Hooks：$latestHooks" -ForegroundColor DarkGray
    }
}

function Build-And-PackPlugin {
    param(
        [string]$Name,
        [string]$ProjectDir,
        [string]$NewVersion,
        [string[]]$ExtraFiles = @(),
        [string[]]$ExtraDirs = @()
    )

    $csprojPath = Join-Path $ProjectDir "$Name.csproj"
    $manifestPath = Join-Path $ProjectDir "$Name.json"
    $zipPath = Join-Path $root "plugins\$Name\latest.zip"

    if (-not [string]::IsNullOrWhiteSpace($NewVersion)) {
        $csprojText = [System.IO.File]::ReadAllText($csprojPath, $utf8NoBom)
        $csprojText = [regex]::Replace($csprojText, '<Version>[^<]+</Version>', "<Version>$NewVersion</Version>")
        [System.IO.File]::WriteAllText($csprojPath, $csprojText, $utf8NoBom)

        $manifestText = [System.IO.File]::ReadAllText($manifestPath, $utf8NoBom)
        $manifestObj = $manifestText | ConvertFrom-Json
        $manifestObj.AssemblyVersion = $NewVersion
        [System.IO.File]::WriteAllText($manifestPath, ($manifestObj | ConvertTo-Json -Depth 10), $utf8NoBom)
        Write-Host "[publish] 已将 $Name 版本号更新为 $NewVersion" -ForegroundColor Cyan
    }

    $manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $curVersion = $manifest.AssemblyVersion

    Write-Host "[publish] 正在编译 $Name v$curVersion ..." -ForegroundColor Cyan
    if ($latestHooks) {
        & $dotnet build $csprojPath -c Release "-p:DalamudLibPath=$latestHooks" | Out-Host
    } else {
        & $dotnet build $csprojPath -c Release | Out-Host
    }
    if ($LASTEXITCODE -ne 0) {
        throw "$Name 编译失败（退出码 $LASTEXITCODE）"
    }

    $dllOut = Join-Path $ProjectDir "bin\Release\$Name.dll"
    $jsonOut = Join-Path $ProjectDir "bin\Release\$Name.json"
    $unixNow = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $downloadUrl = "https://cdn.jsdelivr.net/gh/Senchi-2020/GPoseCam@$releaseTag/plugins/$Name/latest.zip"
    $iconUrl = ""
    $iconSrc = Join-Path $ProjectDir "icon.png"
    if (Test-Path $iconSrc) {
        $iconDst = Join-Path $root "plugins\$Name\icon.png"
        New-Item -ItemType Directory -Force -Path (Split-Path $iconDst) | Out-Null
        Copy-Item -Path $iconSrc -Destination $iconDst -Force
        $iconUrl = "https://cdn.jsdelivr.net/gh/Senchi-2020/GPoseCam@$releaseTag/plugins/$Name/icon.png"

        # 同步写入本地 manifest 的 IconUrl，让本地开发版与压缩包内均直接显示图标
        $mText = [System.IO.File]::ReadAllText($manifestPath, $utf8NoBom)
        $mObj = $mText | ConvertFrom-Json
        if ($mObj.PSObject.Properties["IconUrl"]) {
            $mObj.IconUrl = $iconUrl
        } else {
            $mObj | Add-Member -NotePropertyName "IconUrl" -NotePropertyValue $iconUrl
        }
        [System.IO.File]::WriteAllText($manifestPath, ($mObj | ConvertTo-Json -Depth 10), $utf8NoBom)
        Copy-Item -Path $manifestPath -Destination $jsonOut -Force
        $manifest = $mObj
    }

    $packFiles = @($dllOut, $jsonOut)
    foreach ($extra in $ExtraFiles) {
        $extraPath = Join-Path $ProjectDir "bin\Release\$extra"
        if (-not (Test-Path $extraPath)) {
            throw "缺少附加文件：$extraPath"
        }
        $packFiles += $extraPath
    }
    foreach ($pf in $packFiles) {
        if (-not (Test-Path $pf)) {
            throw "缺少打包文件：$pf"
        }
    }
    New-Item -ItemType Directory -Force -Path (Split-Path $zipPath) | Out-Null
    $stageDir = Join-Path $root "plugins\$Name\_stage"
    if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $stageDir | Out-Null
    try {
        foreach ($pf in $packFiles) {
            Copy-Item -Path $pf -Destination $stageDir -Force
        }
        foreach ($ed in $ExtraDirs) {
            $edSrc = Join-Path $ProjectDir "bin\Release\$ed"
            if (-not (Test-Path $edSrc)) {
                throw "缺少附加目录：$edSrc"
            }
            $edDst = Join-Path $stageDir $ed
            New-Item -ItemType Directory -Force -Path $edDst | Out-Null
            Copy-Item -Path (Join-Path $edSrc "*") -Destination $edDst -Recurse -Force
        }
        if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
        Compress-Archive -Path (Join-Path $stageDir "*") -DestinationPath $zipPath -CompressionLevel Optimal
    } finally {
        if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
    }
    Write-Host "[publish] 已生成 $zipPath" -ForegroundColor Green

    $entry = [ordered]@{
        Author              = $manifest.Author
        Name                = $manifest.Name
        InternalName        = $manifest.InternalName
        AssemblyVersion     = $manifest.AssemblyVersion
        Description         = $manifest.Description
        Punchline           = $manifest.Punchline
        RepoUrl             = "https://github.com/Senchi-2020/GPoseCam"
        ApplicableVersion   = $manifest.ApplicableVersion
        DalamudApiLevel     = $manifest.DalamudApiLevel
        Tags                = $manifest.Tags
        LastUpdate          = $unixNow
        DownloadLinkInstall = $downloadUrl
        DownloadLinkUpdate  = $downloadUrl
        DownloadLinkTesting = $downloadUrl
    }
    if (-not [string]::IsNullOrEmpty($iconUrl)) {
        $entry.IconUrl = $iconUrl
    }
    return $entry
}

$gposeEntry = Build-And-PackPlugin -Name "GPoseCam" -ProjectDir $root -NewVersion $GPoseCamVersion
$autoRollEntry = Build-And-PackPlugin -Name "AutoRoll" -ProjectDir "D:\FF14Plugins\AutoRoll" -NewVersion $AutoRollVersion
$arcadeEntry = Build-And-PackPlugin -Name "EorzeaArcade" -ProjectDir "D:\FF14Plugins\EorzeaArcade" -NewVersion $EorzeaArcadeVersion -ExtraFiles @("jobs_config.json", "icon.png", "Glasswork.dll", "Glasswork.Glass.dll", "Glasswork.Backend.dll", "Glasswork.Dalamud.dll") -ExtraDirs @("Games\SpireCoop\Data")
$adventureEntry = Build-And-PackPlugin -Name "EorzeaAdventure" -ProjectDir "D:\FF14Plugins\EorzeaAdventure" -NewVersion $EorzeaAdventureVersion -ExtraFiles @("icon.png", "Glasswork.dll", "Glasswork.Glass.dll", "Glasswork.Backend.dll", "Glasswork.Dalamud.dll") -ExtraDirs @("Data", "Assets")

$repoJsonPath = Join-Path $root "repo.json"
$repoArray = @($gposeEntry, $autoRollEntry, $arcadeEntry, $adventureEntry)
$repoJson = ConvertTo-Json -InputObject $repoArray -Depth 10
[System.IO.File]::WriteAllText($repoJsonPath, $repoJson, $utf8NoBom)
Write-Host "[publish] 已更新 repo.json（GPoseCam v$($gposeEntry.AssemblyVersion), AutoRoll v$($autoRollEntry.AssemblyVersion), EorzeaArcade v$($arcadeEntry.AssemblyVersion), EorzeaAdventure v$($adventureEntry.AssemblyVersion)）" -ForegroundColor Green

if ($Push) {
    git add -A
    git commit -m "Update plugins ($releaseTag): GPoseCam v$($gposeEntry.AssemblyVersion), AutoRoll v$($autoRollEntry.AssemblyVersion), EorzeaArcade v$($arcadeEntry.AssemblyVersion), EorzeaAdventure v$($adventureEntry.AssemblyVersion)"
    git tag $releaseTag
    git push origin main
    if ($LASTEXITCODE -ne 0) {
        Start-Sleep -Seconds 2
        git push origin main
    }
    git push origin $releaseTag
    if ($LASTEXITCODE -ne 0) {
        Start-Sleep -Seconds 2
        git push origin $releaseTag
    }
    try {
        Invoke-WebRequest -Uri "https://purge.jsdelivr.net/gh/Senchi-2020/GPoseCam@main/repo.json" -TimeoutSec 8 -UseBasicParsing | Out-Null
        Write-Host "[publish] 已刷新 jsDelivr repo.json 缓存！" -ForegroundColor Green
    } catch {
        Write-Host "[publish] 缓存刷新跳过：$($_.Exception.Message)" -ForegroundColor Yellow
    }
    Write-Host "[publish] 已推送到 GitHub（标签：$releaseTag）！" -ForegroundColor Green
} else {
    Write-Host ""
    Write-Host "下一步执行以下命令发布到 GitHub：" -ForegroundColor Yellow
    Write-Host "  git add -A"
    Write-Host "  git commit -m `"Update plugins`""
    Write-Host "  git push origin main"
    Write-Host "（或下次直接运行 .\publish.ps1 -GPoseCamVersion `"1.1.1.0`" -AutoRollVersion `"1.0.1.0`" -EorzeaArcadeVersion `"1.0.1.0`" -Push）"
}
