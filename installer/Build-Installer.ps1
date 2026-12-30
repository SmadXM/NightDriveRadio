#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$WixPath,
    [string]$PackagesPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSScriptRoot
$Source = Join-Path $Root 'src/NightDriveRadio'
$Project = Join-Path $Source 'NightDriveRadio.csproj'
$PublicLock = Join-Path $Source 'packages.lock.json'
$AppName = 'NightDriveRadio'
$Rid = 'win-x64'
$RegistryKey = 'Software\NightDriveRadio\MSI\Components'
$ComponentNamespace = [Guid]'5cde78f8-e4ea-4b04-926b-a65a86975d5d'

function Run-Checked([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed (exit $LASTEXITCODE)." }
}
function Require-File([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Required file is missing: $Path" }
}
function Hex([byte[]]$Bytes) {
    return (($Bytes | ForEach-Object { $_.ToString('x2') }) -join '')
}
function StableId([string]$Prefix, [string]$Path) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hash = Hex ($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Path.Replace('\','/').ToLowerInvariant())))
        return $Prefix + '_' + $hash.Substring(0,32)
    } finally { $sha.Dispose() }
}
function StableGuid([string]$Path) {
    # UUIDv5, network-order namespace bytes + canonical, version-independent component path.
    $nsHex = $ComponentNamespace.ToString('N')
    [byte[]]$ns = for ($i=0; $i -lt 32; $i+=2) { [Convert]::ToByte($nsHex.Substring($i,2),16) }
    [byte[]]$data = $ns + [Text.Encoding]::UTF8.GetBytes($Path.Replace('\','/').ToLowerInvariant())
    $sha = [Security.Cryptography.SHA1]::Create()
    try {
        [byte[]]$h = $sha.ComputeHash($data)
        $h[6] = [byte](($h[6] -band 0x0F) -bor 0x50)
        $h[8] = [byte](($h[8] -band 0x3F) -bor 0x80)
        return ([Guid]::ParseExact((Hex $h).Substring(0,32),'N')).ToString('B')
    } finally { $sha.Dispose() }
}
function EscapeXml([string]$Value) { return [Security.SecurityElement]::Escape($Value) }
function Relative([string]$Base, [string]$Path) {
    $rel = [IO.Path]::GetRelativePath($Base,$Path).Replace('\','/')
    if ([IO.Path]::IsPathRooted($rel) -or $rel -eq '..' -or $rel.StartsWith('../')) {
        throw "Unexpected path outside $Base"
    }
    return $rel
}
function Copy-Safe([string]$From, [string]$To) {
    Require-File $From
    if ((Get-Item -LiteralPath $From -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing reparse-point payload: $From"
    }
    $parent = Split-Path -Parent $To
    [void][IO.Directory]::CreateDirectory($parent)
    if (Test-Path -LiteralPath $To) { throw "Refusing to overwrite staged file: $To" }
    Copy-Item -LiteralPath $From -Destination $To
}
function Write-Utf8([string]$Path,[string]$Text) {
    [IO.File]::WriteAllText($Path,$Text,[Text.UTF8Encoding]::new($false))
}

Require-File $Project
Require-File $PublicLock
Require-File (Join-Path $PSScriptRoot 'Package.wxs')
Require-File (Join-Path $PSScriptRoot 'NAudio-LICENSE.txt')
[xml]$projectXml = Get-Content -LiteralPath $Project -Raw
$version = [string]$projectXml.Project.PropertyGroup.Version
if ($version -notmatch '^([0-9]+)\.([0-9]+)\.([0-9]+)$' -or
    [int]$Matches[1] -gt 255 -or [int]$Matches[2] -gt 255 -or [int]$Matches[3] -gt 65535) {
    throw "Project needs a three-part MSI-compatible Version (major/minor <=255, build <=65535): $version"
}
if ([string]::IsNullOrWhiteSpace($WixPath)) {
    $portable = Join-Path $Root '../DesktopCity/Work/ReleaseToolchain/wix/wix.exe'
    if (Test-Path -LiteralPath $portable -PathType Leaf) { $WixPath = $portable }
    else { $WixPath = (Get-Command wix -CommandType Application -ErrorAction Stop).Source }
}
if (Test-Path -LiteralPath $WixPath -PathType Container) { $WixPath = Join-Path $WixPath 'wix.exe' }
$WixPath = [IO.Path]::GetFullPath($WixPath)
Require-File $WixPath
$wixVersion = ((& $WixPath --version 2>&1) | Out-String).Trim()
if ($LASTEXITCODE -ne 0 -or $wixVersion -notmatch '^4\.0\.6(?:[+\.\s]|$)') {
    throw "Expected WiX CLI 4.0.6; found: $wixVersion"
}
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source

$VersionDir = Join-Path $Root "Work/ReleasePackaging/$version"
$Run = Join-Path $VersionDir ('run-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
if (Test-Path -LiteralPath $Run) { throw "Existing run folder: $Run" }
[void][IO.Directory]::CreateDirectory($Run)
$StageRoot = Join-Path $Run 'source'
$StageSource = Join-Path $StageRoot 'src/NightDriveRadio'
$StageProject = Join-Path $StageSource 'NightDriveRadio.csproj'
$StageLock = Join-Path $StageSource 'packages.lock.json'
$Publish = Join-Path $Run 'publish'
if ([string]::IsNullOrWhiteSpace($PackagesPath)) { $PackagesPath = Join-Path $Root 'Work/ReleasePackaging/NuGetPackages' }
$PackagesPath = [IO.Path]::GetFullPath($PackagesPath)
[void][IO.Directory]::CreateDirectory($PackagesPath)

# Build from an isolated copy. Only source and the named project-owned assets
# are staged. No user data, local settings, source bin/obj, or untracked media.
$sourceExtensions = @('.cs','.csproj','.xaml','.resx','.manifest')
foreach ($file in Get-ChildItem -LiteralPath $Source -Recurse -File -Force) {
    $rel = Relative $Source $file.FullName
    if ($rel -match '(^|/)(bin|obj|\.git|\.vs)(/|$)') { continue }
    if ($file.Extension.ToLowerInvariant() -in $sourceExtensions -or $rel -eq 'packages.lock.json') {
        Copy-Safe $file.FullName (Join-Path $StageSource $rel)
    }
}
foreach ($asset in @('cockpit.png','cockpit-dry.png','cockpit-snow.png','rain.wav','traffic.wav','app.ico','drive-rain.mp4','drive-dry.mp4','drive-snow.mp4')) {
    Copy-Safe (Join-Path (Join-Path $Root 'assets') $asset) (Join-Path (Join-Path $StageRoot 'assets') $asset)
}
Require-File $StageProject
Require-File $StageLock
$publicLockHash = (Get-FileHash -LiteralPath $PublicLock -Algorithm SHA256).Hash
$before = Get-Content -LiteralPath $StageLock -Raw | ConvertFrom-Json -AsHashtable
$baseTargets = @($before['dependencies'].Keys | Where-Object { $_ -notmatch '/' })
if ($baseTargets.Count -ne 1) { throw 'Expected a single base TFM in the public NuGet lock.' }
$baseTfm = $baseTargets[0]
$basePackages = $before['dependencies'][$baseTfm]
if ($basePackages['NAudio']['resolved'] -cne '3.4.0' -or $basePackages['NAudio']['requested'] -cne '[3.4.0, 3.4.0]') {
    throw 'The published NAudio lock must remain exactly 3.4.0.'
}

# The existing lock is RID-neutral. Add the Windows RID only to the isolated copy.
Run-Checked $dotnet @('restore',$StageProject,'--runtime',$Rid,'--packages',$PackagesPath,
    '--source','https://api.nuget.org/v3/index.json','--force-evaluate',
    '-p:RestorePackagesWithLockFile=true','-p:RestoreLockedMode=false','-p:SelfContained=true')
$after = Get-Content -LiteralPath $StageLock -Raw | ConvertFrom-Json -AsHashtable
$targets = $after['dependencies']
if (!$targets.Contains($baseTfm) -or !$targets.Contains("$baseTfm/$Rid")) {
    throw 'RID restore did not produce the expected framework and Windows x64 targets.'
}
# No change to a previously pinned package's version, content hash, or direct requirement.
# RID targets may have an empty package list (inherited from the base target).
foreach ($name in $basePackages.Keys) {
    $expected = $basePackages[$name]
    $actual = $targets[$baseTfm][$name]
    if (!$actual -or $actual['resolved'] -cne $expected['resolved'] -or
        $actual['contentHash'] -cne $expected['contentHash'] -or
        $actual['type'] -cne $expected['type'] -or
        $actual['requested'] -cne $expected['requested']) {
        throw "Public package lock drift after Windows RID restore: $name"
    }
}
$runtimePackages = @('Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64','Microsoft.NETCore.App.Host.win-x64')
foreach ($target in $targets.Values) {
    foreach ($name in $target.Keys) {
        if ($basePackages.Contains($name)) {
            if ($target[$name]['resolved'] -cne $basePackages[$name]['resolved'] -or
                $target[$name]['contentHash'] -cne $basePackages[$name]['contentHash']) {
                throw "RID changed a pinned dependency: $name"
            }
        } elseif ($name -notin $runtimePackages) {
            throw "Unexpected dependency not in the public lock: $name"
        }
    }
}
if ((Get-FileHash -LiteralPath $PublicLock -Algorithm SHA256).Hash -cne $publicLockHash) {
    throw 'The public lock changed during isolated restoration; stop.'
}
$effectiveLockHash = (Get-FileHash -LiteralPath $StageLock -Algorithm SHA256).Hash

Run-Checked $dotnet @('publish',$StageProject,'-c','Release','--runtime',$Rid,'--self-contained','true',
    '--no-restore','-o',$Publish,'-p:PublishSingleFile=false','-p:PublishTrimmed=false',
    '-p:DebugType=None','-p:DebugSymbols=false','-p:RestoreLockedMode=true')
if ((Get-FileHash -LiteralPath $StageLock -Algorithm SHA256).Hash -cne $effectiveLockHash -or
    (Get-FileHash -LiteralPath $PublicLock -Algorithm SHA256).Hash -cne $publicLockHash) {
    throw 'A lock changed during no-restore publication; stop.'
}
foreach ($file in @("$AppName.exe","$AppName.dll","$AppName.deps.json","$AppName.runtimeconfig.json",
                     'coreclr.dll','PresentationFramework.dll','NAudio.dll','NAudio.Core.dll',
                     'NAudio.Midi.dll','NAudio.Wasapi.dll','NAudio.WinMM.dll','System.Numerics.Tensors.dll',
                     'assets/cockpit.png','assets/cockpit-dry.png','assets/cockpit-snow.png','assets/rain.wav','assets/traffic.wav')) {
    Require-File (Join-Path $Publish $file)
}
$deps = Get-Content -LiteralPath (Join-Path $Publish "$AppName.deps.json") -Raw | ConvertFrom-Json -AsHashtable
if (!$deps['runtimeTarget']['name'].EndsWith("/$Rid",[StringComparison]::Ordinal)) {
    throw 'Published runtime target is not win-x64.'
}
$config = Get-Content -LiteralPath (Join-Path $Publish "$AppName.runtimeconfig.json") -Raw | ConvertFrom-Json -AsHashtable
$frameworks = @($config['runtimeOptions']['includedFrameworks'])
if (!($frameworks | Where-Object { $_['name'] -eq 'Microsoft.NETCore.App' }) -or
    !($frameworks | Where-Object { $_['name'] -eq 'Microsoft.WindowsDesktop.App' })) {
    throw 'Self-contained Windows Desktop runtime was not confirmed in published runtimeconfig.'
}

# The runtime packs are restored into the explicit NuGet cache. Copy their actual
# license/notice files into the published tree; do not generate or guess their contents.
$NoticeDir = Join-Path $Publish 'ThirdPartyNotices'
[void][IO.Directory]::CreateDirectory($NoticeDir)
Copy-Safe (Join-Path $PSScriptRoot 'NAudio-LICENSE.txt') (Join-Path $NoticeDir 'NAudio-3.4.0-LICENSE.txt')
function Copy-PackageNotices([string]$Id,[string]$Version,[bool]$Required,[bool]$RequireNotice = $true) {
    $packageDir = Join-Path (Join-Path $PackagesPath $Id.ToLowerInvariant()) $Version
    if (!(Test-Path -LiteralPath $packageDir -PathType Container)) {
        if ($Required) { throw "Restored package directory missing: $Id $Version" }
        return
    }
    $licenseFiles = @(Get-ChildItem -LiteralPath $packageDir -File -Recurse | Where-Object {
        $_.Name -match '^(LICENSE|LICENCE)([-_.].*)?$' -or $_.Name -match '^THIRD[-_ ]?PARTY[-_ ]?NOTICES?(\.[a-z]+)?$'
    } | Sort-Object @{Expression={$_.FullName.Length}},FullName)
    $license = $licenseFiles | Where-Object { $_.Name -match '^(LICENSE|LICENCE)' } | Select-Object -First 1
    $notice = $licenseFiles | Where-Object { $_.Name -match '^THIRD' } | Select-Object -First 1
    if ($Required -and (!$license -or ($RequireNotice -and !$notice))) { throw "Required license/notice missing from restored $Id $Version package." }
    if ($license) { Copy-Safe $license.FullName (Join-Path $NoticeDir "$Id-$Version-LICENSE.txt") }
    if ($notice) { Copy-Safe $notice.FullName (Join-Path $NoticeDir "$Id-$Version-THIRD-PARTY-NOTICES.txt") }
}
Copy-PackageNotices 'System.Numerics.Tensors' ([string]$basePackages['System.Numerics.Tensors']['resolved']) $true
$coreVersion = [string](($frameworks | Where-Object { $_['name'] -eq 'Microsoft.NETCore.App' } | Select-Object -First 1)['version'])
$desktopVersion = [string](($frameworks | Where-Object { $_['name'] -eq 'Microsoft.WindowsDesktop.App' } | Select-Object -First 1)['version'])
Copy-PackageNotices 'Microsoft.NETCore.App.Runtime.win-x64' $coreVersion $true
# The official WindowsDesktop runtime pack 10.0.11 has LICENSE but no separate notice.
Copy-PackageNotices 'Microsoft.WindowsDesktop.App.Runtime.win-x64' $desktopVersion $true $false
# The apphost is covered by the core runtime notice; include a distinct host
# package's notices as well when present.
Copy-PackageNotices 'Microsoft.NETCore.App.Host.win-x64' $coreVersion $false

$PayloadFiles = @(Get-ChildItem -LiteralPath $Publish -File -Recurse -Force)
if (!$PayloadFiles.Count) { throw 'Empty publish output.' }
$ownedMedia = @('assets/cockpit.png','assets/cockpit-dry.png','assets/cockpit-snow.png','assets/rain.wav','assets/traffic.wav')
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $PayloadFiles) {
    $rel = Relative $Publish $file.FullName
    if (!$seen.Add($rel)) { throw "Duplicate case-insensitive payload: $rel" }
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected reparse-point payload: $rel" }
    if ($file.Extension -match '^\.(pdb|wixpdb|pfx|pem|key|mp3|flac|ogg|m4a|aac|wma|log|bak|tmp|user)$' -or
        $file.Name -match '^(settings\.json|city\.json|appsettings.*\.json|\.env.*)$' -or
        (($file.Extension -match '^\.(png|jpe?g|wav|webp)$') -and $rel -notin $ownedMedia)) {
        throw "Refusing to package unexpected media, private data, or symbols: $rel"
    }
}
# Harvest the exact self-contained tree using stable path-derived identifiers and
# component GUIDs. Each per-user component has a dedicated HKCU registry keypath.
# RemoveFolder on uninstall removes only empty application-owned folders.
$componentRefs = [Collections.Generic.List[string]]::new()
$lines = [Collections.Generic.List[string]]::new()
function Add-DirectoryPayload([string]$Folder,[string]$Rel,[string]$Indent) {
    $dirKey = if ($Rel) { $Rel } else { '@root' }
    $cleanupId = StableId 'CD' $dirKey
    $cleanupGuid = StableGuid ('directory:'+$dirKey)
    $removeId = StableId 'RD' $dirKey
    $lines.Add("$Indent<Component Id=`"$cleanupId`" Guid=`"$cleanupGuid`">")
    $lines.Add("$Indent  <CreateFolder />")
    $lines.Add("$Indent  <RemoveFolder Id=`"$removeId`" On=`"uninstall`" />")
    $lines.Add("$Indent  <RegistryValue Root=`"HKCU`" Key=`"$RegistryKey`" Name=`"$cleanupId`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
    $lines.Add("$Indent</Component>")
    $componentRefs.Add($cleanupId)
    foreach ($file in Get-ChildItem -LiteralPath $Folder -File -Force | Sort-Object Name) {
        $fileRel = Relative $Publish $file.FullName
        $componentId = StableId 'C' $fileRel
        $fileId = StableId 'F' $fileRel
        $guid = StableGuid ('file:'+$fileRel)
        $source = EscapeXml $file.FullName
        $name = EscapeXml $file.Name
        $lines.Add("$Indent<Component Id=`"$componentId`" Guid=`"$guid`">")
        $lines.Add("$Indent  <File Id=`"$fileId`" Name=`"$name`" Source=`"$source`" />")
        $lines.Add("$Indent  <RegistryValue Root=`"HKCU`" Key=`"$RegistryKey`" Name=`"$componentId`" Type=`"integer`" Value=`"1`" KeyPath=`"yes`" />")
        $lines.Add("$Indent</Component>")
        $componentRefs.Add($componentId)
    }
    foreach ($dir in Get-ChildItem -LiteralPath $Folder -Directory -Force | Sort-Object Name) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected reparse-point directory: $($dir.FullName)" }
        $dirRel = Relative $Publish $dir.FullName
        $id = StableId 'D' $dirRel
        $name = EscapeXml $dir.Name
        $lines.Add("$Indent<Directory Id=`"$id`" Name=`"$name`">")
        Add-DirectoryPayload $dir.FullName $dirRel ($Indent+'  ')
        $lines.Add("$Indent</Directory>")
    }
}
$lines.Add('<?xml version="1.0" encoding="utf-8"?>')
$lines.Add('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">')
$lines.Add('  <Fragment>')
$lines.Add('    <DirectoryRef Id="INSTALLFOLDER">')
Add-DirectoryPayload $Publish '' '      '
$lines.Add('    </DirectoryRef>')
$lines.Add('  </Fragment>')
$lines.Add('  <Fragment>')
$lines.Add('    <ComponentGroup Id="AppPayload">')
foreach ($id in $componentRefs) { $lines.Add("      <ComponentRef Id=`"$id`" />") }
$lines.Add('    </ComponentGroup>')
$lines.Add('  </Fragment>')
$lines.Add('</Wix>')
$PayloadWxs = Join-Path $Run 'Payload.wxs'
Write-Utf8 $PayloadWxs ($lines -join "`n")
$Msi = Join-Path $Run "NightDriveRadio-v$version-win-x64.msi"
$AppFileId = StableId 'F' "$AppName.exe"
$AppIconSource = Join-Path $StageRoot 'assets/app.ico'
Require-File $AppIconSource
$WixObj = Join-Path $Run 'wixobj'
[void][IO.Directory]::CreateDirectory($WixObj)
Run-Checked $WixPath @('build','-arch','x64','-d',"ProductVersion=$version",'-d',"AppFileId=$AppFileId",'-d',"AppIconSource=$AppIconSource",
    '-pdbtype','none','-intermediateFolder',$WixObj,'-out',$Msi,(Join-Path $PSScriptRoot 'Package.wxs'),$PayloadWxs)
Require-File $Msi
$msiHash = (Get-FileHash -LiteralPath $Msi -Algorithm SHA256).Hash
$manifest = [ordered]@{
    product = 'Night Drive Radio'
    version = $version
    rid = $Rid
    wixVersion = $wixVersion
    publicNuGetLockSha256 = $publicLockHash
    effectiveNuGetLockSha256 = $effectiveLockHash
    runtime = @{core=$coreVersion;desktop=$desktopVersion}
    installer = @{name=(Split-Path -Leaf $Msi);bytes=(Get-Item -LiteralPath $Msi).Length;sha256=$msiHash}
    payload = @($PayloadFiles | Sort-Object FullName | ForEach-Object {
        @{path=(Relative $Publish $_.FullName);bytes=$_.Length;sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
    })
}
Write-Utf8 (Join-Path $Run 'BUILD_RECEIPT.json') ($manifest | ConvertTo-Json -Depth 8)
Write-Utf8 ($Msi+'.sha256') ($msiHash.ToLowerInvariant()+'  '+(Split-Path -Leaf $Msi)+"`n")
Write-Host "MSI: $Msi"
Write-Host "SHA256: $msiHash"
Write-Host "Build receipt: $(Join-Path $Run 'BUILD_RECEIPT.json')"
