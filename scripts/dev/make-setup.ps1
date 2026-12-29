# Build a double-click installer exe into <REPO_ROOT>\dist.
# Double-click entry: 02_打包安装包.bat. Does not install and does not start Prod.

param(
    [string]$Version = '',
    [string]$ConfirmSetup = '',
    [switch]$NonInteractive,
    [switch]$PreconditionsOnly,
    [string]$RepoRoot = '',
    [string]$ReleaseRoot = '',
    [string]$ProdRoot = ''
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
}
$RepoRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
if ([string]::IsNullOrWhiteSpace($ReleaseRoot)) {
    if (-not [string]::IsNullOrWhiteSpace($env:BROWSEKIT_RELEASE_ROOT)) {
        $ReleaseRoot = $env:BROWSEKIT_RELEASE_ROOT
    } else {
        $ReleaseRoot = 'E:\01_Work\03_Release\01_Personal\018-BrowseKit'
    }
}
if ([string]::IsNullOrWhiteSpace($ProdRoot)) {
    if (-not [string]::IsNullOrWhiteSpace($env:BROWSEKIT_PROD_ROOT)) {
        $ProdRoot = $env:BROWSEKIT_PROD_ROOT
    } else {
        $ProdRoot = 'E:\01_Work\04_Prod\01_Personal\018-BrowseKit'
    }
}

function Fail([string]$Message) {
    Write-Host "[Setup] 失败：$Message"
    exit 1
}

function Say([string]$Message) {
    Write-Host "[Setup] $Message"
}

Say '从当前开发目录打包安装程序。'
Say '输出到仓库 dist 目录。不会安装，也不会启动 Prod。'

. (Join-Path $PSScriptRoot 'confirm-yn.ps1')
. (Join-Path $RepoRoot 'scripts\release\resolve-release-version.ps1')

$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$headText = @(& git -C $RepoRoot rev-parse HEAD 2>$null)
$headCode = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($headCode -ne 0 -or $headText.Count -eq 0) {
    Fail '没有 Git 修订，不能打包安装程序。请先双击 01_提交GitHub.bat。'
}
$head = ([string]$headText[0]).Trim()
$branch = ((& git -C $RepoRoot rev-parse --abbrev-ref HEAD) | Out-String).Trim()
$dirty = @(& git -C $RepoRoot status --porcelain)
if ($dirty.Count -gt 0) {
    Fail '工作区有未提交的修改。不能从未提交的内容打包安装程序。'
}

$remotes = @(& git -C $RepoRoot remote)
if ($remotes -notcontains 'origin') {
    Fail '没有 GitHub 远程仓库，修订尚未被远程确认。'
}
$prev = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
$remoteLines = @(& git -C $RepoRoot ls-remote --heads origin "refs/heads/$branch" 2>&1)
$remoteCode = $LASTEXITCODE
$ErrorActionPreference = $prev
if ($remoteCode -ne 0) {
    Fail '无法确认 GitHub 上的修订。'
}
$remoteSha = ''
foreach ($line in $remoteLines) {
    if ([string]$line -match '^([0-9a-f]{40})\s+') { $remoteSha = $Matches[1] }
}
if ($remoteSha -ne $head) {
    Fail "本地修订 $head 与 GitHub 分支 $branch 的修订不一致。"
}

$versionInfo = $null
try {
    $versionInfo = Resolve-NextReleaseVersion -RepoRoot $RepoRoot -ReleaseRoot $ReleaseRoot -ProdRoot $ProdRoot
}
catch {
    Fail $_.Exception.Message
}

Write-Host '================================'
Write-Host 'BrowseKit 安装包'
Write-Host '================================'
Write-Host ''
Write-Host ("已有最新版本：{0}" -f $versionInfo.LatestVersion)
Write-Host ("建议下一版本：{0}" -f $versionInfo.NextVersion)
Write-Host ("版本来源：{0}" -f $versionInfo.VersionSource)
Write-Host ''

if ([string]::IsNullOrWhiteSpace($Version)) {
    if (-not $NonInteractive) {
        $typed = Read-Host ('请输入版本号，直接回车使用 ' + $versionInfo.NextVersion)
        if ([string]::IsNullOrWhiteSpace($typed)) {
            $Version = $versionInfo.NextVersion
        } else {
            $Version = $typed.Trim()
        }
    } else {
        $Version = $versionInfo.NextVersion
    }
}

if ($Version -notmatch '^v\d+\.\d+\.\d+$') {
    if ($Version -match '^\d+\.\d+\.\d+$') { $Version = 'v' + $Version }
}
if ($Version -notmatch '^v\d+\.\d+\.\d+$') {
    Fail "版本号必须是 vX.Y.Z。当前：$Version"
}

try {
    Test-ReleaseVersionAvailable -Version $Version -ReleaseRoot $ReleaseRoot -ProdRoot $ProdRoot
}
catch {
    Fail $_.Exception.Message
}

$distRoot = Join-Path $RepoRoot 'dist'
$setupName = 'BrowseKit-Setup-' + $Version + '.exe'
$setupPath = Join-Path $distRoot $setupName

Write-Host ("本次打包版本：{0}" -f $Version)
Write-Host ("输出文件：{0}" -f $setupPath)
Write-Host ''

if (-not $NonInteractive) {
    if (-not (Confirm-YesNo -Prompt '开始打包安装程序 (Y/N):')) {
        Say '已取消。没有生成安装程序。'
        exit 0
    }
}
elseif (-not (Test-YesAnswer -Answer $ConfirmSetup -LegacyAccepted @("YES-SETUP $Version"))) {
    Say '已取消。没有生成安装程序。'
    exit 0
}

if ($PreconditionsOnly) {
    Say '预检查通过。按测试模式停止，没有生成安装程序。'
    exit 0
}

Say '正在执行脚本语法检查。'
$bad = 0
foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'scripts') -Recurse -Filter '*.ps1' -File)) {
    $tokens = $null
    $errors = $null
    [void][System.Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$errors)
    if ($errors -and @($errors).Count -gt 0) {
        Say ("语法错误：" + $file.FullName)
        $bad++
    }
}
if ($bad -gt 0) { Fail '脚本语法检查失败。没有生成安装程序。' }

$stageRoot = Join-Path ([IO.Path]::GetTempPath()) ('browsekit-setup-stage-' + [Guid]::NewGuid().ToString('N'))
$payloadRoot = Join-Path $stageRoot 'payload'
$setupPublish = Join-Path $stageRoot 'setup'
$zipPath = Join-Path $stageRoot 'payload.zip'
New-Item -ItemType Directory -Force -Path $stageRoot | Out-Null

try {
    Say '正在整理安装文件。'
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RepoRoot 'scripts\release\package-release.ps1') -Version $Version -OutputRoot $payloadRoot -ProdRoot $ProdRoot
    if ($LASTEXITCODE -ne 0) { Fail '整理安装文件失败。' }
    $versionDir = Join-Path $payloadRoot $Version
    if (-not (Test-Path -LiteralPath (Join-Path $versionDir 'app\BrowseKit.App.exe'))) {
        Fail '安装文件缺少 app\BrowseKit.App.exe。'
    }

    Say '正在压缩安装文件。'
    if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($versionDir, $zipPath, [IO.Compression.CompressionLevel]::Optimal, $false)

    $dotnetCmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if (-not $dotnetCmd) { $dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue }
    if (-not $dotnetCmd) { Fail '未找到 dotnet，无法编译安装程序。' }

    $setupProject = Join-Path $RepoRoot 'desktop\BrowseKit.Setup\BrowseKit.Setup.csproj'
    if (-not (Test-Path -LiteralPath $setupProject)) { Fail '缺少 desktop\BrowseKit.Setup\BrowseKit.Setup.csproj' }

    Say '正在编译安装程序。'
    & $dotnetCmd.Source publish $setupProject -c Release -r win-x64 --self-contained true '-p:PublishSingleFile=true' '-p:DebugType=None' '-p:DebugSymbols=false' -o $setupPublish
    if ($LASTEXITCODE -ne 0) { Fail '编译安装程序失败。' }
    $stub = Join-Path $setupPublish 'BrowseKit.Setup.exe'
    if (-not (Test-Path -LiteralPath $stub)) { Fail '没有生成 BrowseKit.Setup.exe。' }

    if (-not (Test-Path -LiteralPath $distRoot)) { New-Item -ItemType Directory -Path $distRoot -Force | Out-Null }
    if (Test-Path -LiteralPath $setupPath) { Remove-Item -LiteralPath $setupPath -Force }

    Say '正在合成可双击的安装包。'
    $stubBytes = [IO.File]::ReadAllBytes($stub)
    $zipBytes = [IO.File]::ReadAllBytes($zipPath)
    $lengthBytes = [BitConverter]::GetBytes([int64]$zipBytes.LongLength)
    $magicBytes = [Text.Encoding]::ASCII.GetBytes('BKITSFX1')
    $out = New-Object IO.FileStream($setupPath, [IO.FileMode]::Create, [IO.FileAccess]::Write)
    try {
        $out.Write($stubBytes, 0, $stubBytes.Length)
        $out.Write($zipBytes, 0, $zipBytes.Length)
        $out.Write($lengthBytes, 0, $lengthBytes.Length)
        $out.Write($magicBytes, 0, $magicBytes.Length)
    }
    finally {
        $out.Close()
    }

    if (-not (Test-Path -LiteralPath $setupPath)) { Fail '没有写出安装包。' }
    Say "安装包已生成：$setupPath"
    Say '下一步：双击该 exe 安装。安装完成后用桌面快捷方式 BrowseKit 启动。'
}
catch {
    Fail $_.Exception.Message
}
finally {
    if (Test-Path -LiteralPath $stageRoot) {
        Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
exit 0
