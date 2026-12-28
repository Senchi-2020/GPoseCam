param(
    [string]$Version = "",
    [string]$GPoseCamVersion = "",
    [string]$AutoRollVersion = "",
    [string]$EorzeaArcadeVersion = "",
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

function Build-And-PackPlugin {
    param(
        [string]$Name,
        [string]$ProjectDir,
        [string]$NewVersion,
        [string[]]$ExtraFiles = @()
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
    & $dotnet build $csprojPath -c Release | Out-Host
    if ($LASTEXITCODE -ne 0) {
        throw "$Name 编译失败（退出码 $LASTEXITCODE）"
    }

    $dllOut = Join-Path $ProjectDir "bin\Release\$Name.dll"
    $jsonOut = Join-Path $ProjectDir "bin\Release\$Name.json"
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
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    Compress-Archive -Path $packFiles -DestinationPath $zipPath -CompressionLevel Optimal
    Write-Host "[publish] 已生成 $zipPath" -ForegroundColor Green

    $unixNow = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $downloadUrl = "https://raw.githubusercontent.com/Senchi-2020/GPoseCam/main/plugins/$Name/latest.zip"
    $iconUrl = ""
    $iconSrc = Join-Path $ProjectDir "icon.png"
    if (Test-Path $iconSrc) {
        $iconDst = Join-Path $root "plugins\$Name\icon.png"
        Copy-Item -Path $iconSrc -Destination $iconDst -Force
        $iconUrl = "https://raw.githubusercontent.com/Senchi-2020/GPoseCam/main/plugins/$Name/icon.png"
    }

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
$arcadeEntry = Build-And-PackPlugin -Name "EorzeaArcade" -ProjectDir "D:\FF14Plugins\EorzeaArcade" -NewVersion $EorzeaArcadeVersion -ExtraFiles @("jobs_config.json", "icon.png")

$repoJsonPath = Join-Path $root "repo.json"
$repoArray = @($gposeEntry, $autoRollEntry, $arcadeEntry)
$repoJson = ConvertTo-Json -InputObject $repoArray -Depth 10
[System.IO.File]::WriteAllText($repoJsonPath, $repoJson, $utf8NoBom)
Write-Host "[publish] 已更新 repo.json（GPoseCam v$($gposeEntry.AssemblyVersion), AutoRoll v$($autoRollEntry.AssemblyVersion), EorzeaArcade v$($arcadeEntry.AssemblyVersion)）" -ForegroundColor Green

if ($Push) {
    git add -A
    git commit -m "Update plugins: GPoseCam v$($gposeEntry.AssemblyVersion), AutoRoll v$($autoRollEntry.AssemblyVersion), EorzeaArcade v$($arcadeEntry.AssemblyVersion)"
    git push origin main
    Write-Host "[publish] 已推送到 GitHub！" -ForegroundColor Green
} else {
    Write-Host ""
    Write-Host "下一步执行以下命令发布到 GitHub：" -ForegroundColor Yellow
    Write-Host "  git add -A"
    Write-Host "  git commit -m `"Update plugins`""
    Write-Host "  git push origin main"
    Write-Host "（或下次直接运行 .\publish.ps1 -GPoseCamVersion `"1.1.1.0`" -AutoRollVersion `"1.0.1.0`" -EorzeaArcadeVersion `"1.0.1.0`" -Push）"
}
