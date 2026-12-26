param(
    [string]$Version = "",
    [switch]$Push
)

$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
Set-Location $root

$csprojPath = Join-Path $root "GPoseCam.csproj"
$manifestPath = Join-Path $root "GPoseCam.json"
$repoJsonPath = Join-Path $root "repo.json"
$zipPath = Join-Path $root "plugins\GPoseCam\latest.zip"
$dotnet = "D:\Dev\dotnet10\dotnet.exe"

if (-not (Test-Path $dotnet)) {
    throw "未找到 .NET 10 SDK：$dotnet"
}

$utf8NoBom = [System.Text.UTF8Encoding]::new($false)

# 1. 可选更新版本号
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $csprojText = [System.IO.File]::ReadAllText($csprojPath, $utf8NoBom)
    $csprojText = [regex]::Replace($csprojText, '<Version>[^<]+</Version>', "<Version>$Version</Version>")
    [System.IO.File]::WriteAllText($csprojPath, $csprojText, $utf8NoBom)

    $manifestText = [System.IO.File]::ReadAllText($manifestPath, $utf8NoBom)
    $manifestObj = $manifestText | ConvertFrom-Json
    $manifestObj.AssemblyVersion = $Version
    [System.IO.File]::WriteAllText($manifestPath, ($manifestObj | ConvertTo-Json -Depth 10), $utf8NoBom)
    Write-Host "[publish] 已将版本号更新为 $Version" -ForegroundColor Cyan
}

# 读取当前 manifest
$manifest = Get-Content $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$curVersion = $manifest.AssemblyVersion

# 2. 编译 Release
Write-Host "[publish] 正在编译 GPoseCam v$curVersion ..." -ForegroundColor Cyan
$env:NUGET_PACKAGES = "D:\Dev\nuget-cache"
$env:DOTNET_CLI_HOME = "D:\Dev\dotnet-home"
& $dotnet build $csprojPath -c Release
if ($LASTEXITCODE -ne 0) {
    throw "编译失败（退出码 $LASTEXITCODE）"
}

# 3. 打包 plugins/GPoseCam/latest.zip（根目录直接放 dll 与 json）
$dllOut = Join-Path $root "bin\Release\GPoseCam.dll"
$jsonOut = Join-Path $root "bin\Release\GPoseCam.json"
New-Item -ItemType Directory -Force -Path (Split-Path $zipPath) | Out-Null
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path @($dllOut, $jsonOut) -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "[publish] 已生成 $zipPath" -ForegroundColor Green

# 4. 更新 repo.json
$unixNow = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$downloadUrl = "https://raw.githubusercontent.com/Senchi-2020/GPoseCam/main/plugins/GPoseCam/latest.zip"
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
$repoArray = @($entry)
$repoJson = ConvertTo-Json -InputObject $repoArray -Depth 10
[System.IO.File]::WriteAllText($repoJsonPath, $repoJson, $utf8NoBom)
Write-Host "[publish] 已更新 repo.json (AssemblyVersion=$curVersion, LastUpdate=$unixNow)" -ForegroundColor Green

# 5. 可选自动提交并推送
if ($Push) {
    git add -A
    git commit -m "Release GPoseCam v$curVersion"
    git push -u origin main
    Write-Host "[publish] 已推送到 GitHub！" -ForegroundColor Green
} else {
    Write-Host ""
    Write-Host "下一步执行以下命令发布到 GitHub：" -ForegroundColor Yellow
    Write-Host "  git add -A"
    Write-Host "  git commit -m `"Release GPoseCam v$curVersion`""
    Write-Host "  git push -u origin main"
    Write-Host "（或下次直接运行 .\publish.ps1 -Version `"1.1.1.0`" -Push）"
}
