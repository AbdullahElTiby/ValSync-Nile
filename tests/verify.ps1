param(
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

$script:Root = Split-Path -Parent $PSScriptRoot
$script:Passed = 0
$script:Failures = New-Object 'System.Collections.Generic.List[string]'
$script:SelfTestText = $null
$script:PreviewExe = Join-Path $script:Root 'gui\obj\VALSYNC-Nile-preview.exe'
$script:DistExe = Join-Path $script:Root 'dist\VALSYNC-Nile.exe'

function Assert-True {
    param(
        [bool]$Condition,
        [string]$Message
    )
    if (-not $Condition) { throw $Message }
}

function Invoke-Check {
    param(
        [string]$Name,
        [scriptblock]$Body
    )
    try {
        & $Body
        $script:Passed++
        Write-Host ("[PASS] " + $Name) -ForegroundColor Green
    }
    catch {
        $msg = $_.Exception.Message
        $script:Failures.Add($Name + ': ' + $msg)
        Write-Host ("[FAIL] " + $Name + ': ' + $msg) -ForegroundColor Red
    }
}

function Quote-ProcessArg {
    param([string]$Value)
    if ($Value -match '[\s"]') {
        return '"' + ($Value -replace '"', '\"') + '"'
    }
    return $Value
}

function Invoke-Process {
    param(
        [string]$FilePath,
        [string[]]$Arguments = @(),
        [string]$WorkingDirectory = $script:Root,
        [int]$TimeoutMs = 120000
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FilePath
    $psi.Arguments = (@($Arguments | ForEach-Object { Quote-ProcessArg $_ }) -join ' ')
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $p = [System.Diagnostics.Process]::Start($psi)
    try {
        $stdoutTask = $p.StandardOutput.ReadToEndAsync()
        $stderrTask = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit($TimeoutMs)) {
            try { $p.Kill() } catch { }
            throw "Timed out after $TimeoutMs ms: $FilePath"
        }
        $p.WaitForExit()
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        if ($p.ExitCode -ne 0) {
            $detail = ($stderr + ' ' + $stdout).Trim()
            throw "$FilePath exited with code $($p.ExitCode): $detail"
        }
        return $stdout
    }
    finally {
        $p.Dispose()
    }
}

function ConvertTo-FourPartVersion {
    param([string]$Version)
    if ($null -eq $Version) { return '' }
    $text = $Version.Trim()
    if ($text.Length -eq 0) { return '' }
    if ($text.StartsWith('v') -or $text.StartsWith('V')) { $text = $text.Substring(1) }
    $parts = @($text.Split('.'))
    while ($parts.Count -lt 4) { $parts += '0' }
    return ($parts -join '.')
}

function Get-CmdProfileValue {
    param(
        [string]$ScriptName,
        [string]$VariableName,
        [int]$Profile
    )
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = if ($env:ComSpec) { $env:ComSpec } else { 'cmd.exe' }
    $psi.Arguments = '/d /c "call .\' + $ScriptName + ' ' + $Profile + ' >nul & set ' + $VariableName + '"'
    $psi.WorkingDirectory = $script:Root
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true

    $p = [System.Diagnostics.Process]::Start($psi)
    try {
        $stdoutTask = $p.StandardOutput.ReadToEndAsync()
        $stderrTask = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit(15000)) {
            try { $p.Kill() } catch { }
            throw "cmd.exe timed out reading $VariableName from $ScriptName $Profile"
        }
        $p.WaitForExit()
        $stdout = $stdoutTask.GetAwaiter().GetResult()
        $stderr = $stderrTask.GetAwaiter().GetResult()
        if ($p.ExitCode -ne 0) {
            throw "cmd.exe failed while reading $VariableName from $ScriptName $Profile (exit $($p.ExitCode)): $stderr"
        }
    }
    finally {
        $p.Dispose()
    }

    $prefix = $VariableName + '='
    foreach ($line in ($stdout -split "\r?\n")) {
        if ($line.StartsWith($prefix, [System.StringComparison]::Ordinal)) {
            return $line.Substring($prefix.Length)
        }
    }
    throw "Could not read $VariableName from $ScriptName $Profile"
}

function ConvertFrom-SelfTestBinPath {
    param([string]$Value)
    $text = $Value.Trim()
    if ($text.Length -ge 2 -and $text.StartsWith('"') -and $text.EndsWith('"')) {
        $text = $text.Substring(1, $text.Length - 2)
    }
    $text = $text.Replace('\"', '"')
    if ($text -notmatch '^"([^"]+)"\s*(.*)$') {
        throw "Unexpected BinPath format in selftest output: $Value"
    }
    return @{
        Exe  = $Matches[1]
        Args = $Matches[2]
    }
}

function Get-ParsedSelfTest {
    if ($null -eq $script:SelfTestText) {
        throw 'Self-test output is not available'
    }
    $web = @{}
    $voice = @{}
    $resources = @()
    foreach ($line in ($script:SelfTestText -split "\r?\n")) {
        if ($line -match '^web\s+(\d+):\s+(.+)$') {
            $web[[int]$Matches[1]] = $Matches[2].Trim()
        }
        elseif ($line -match '^voice\s+(\d+):\s+(.+)$') {
            $voice[[int]$Matches[1]] = $Matches[2].Trim()
        }
        elseif ($line -match '^resources:\s*(.*)$') {
            $resources = @($Matches[1].Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_.Length -gt 0 })
        }
    }
    return @{
        Web       = $web
        Voice     = $voice
        Resources = $resources
    }
}

function Normalize-EnginePaths {
    param(
        [string]$Text,
        [string]$EngineDir
    )
    $s = $Text.Replace('\', '/')
    $enginePrefix = $EngineDir.Replace('\', '/').TrimEnd('/') + '/'
    $repoPrefix = $script:Root.Replace('\', '/').TrimEnd('/') + '/'
    $s = [regex]::Replace($s, [regex]::Escape($enginePrefix), '<ENGINE>/', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    $s = [regex]::Replace($s, [regex]::Escape($repoPrefix), '<ENGINE>/', [System.Text.RegularExpressions.RegexOptions]::IgnoreCase)
    return $s
}

Write-Host 'VALSYNC Nile test suite' -ForegroundColor Cyan
Write-Host ("Repository: " + $script:Root)

# ---------------------------------------------------------------- 1. binary integrity

Invoke-Check 'Binary integrity (SHA-256 and size)' {
    $hashFile = Join-Path $script:Root 'tests\binary-hashes.json'
    Assert-True (Test-Path -LiteralPath $hashFile -PathType Leaf) "Missing $hashFile"
    $manifest = Get-Content -LiteralPath $hashFile -Raw | ConvertFrom-Json
    $entries = @($manifest.PSObject.Properties)
    Assert-True ($entries.Count -gt 0) 'tests/binary-hashes.json has no entries'
    foreach ($entry in $entries) {
        $rel = $entry.Name
        $expectedHash = ([string]$entry.Value.sha256).ToUpperInvariant()
        $expectedSize = [int64]$entry.Value.size
        $full = Join-Path $script:Root ($rel -replace '/', '\')
        Assert-True (Test-Path -LiteralPath $full -PathType Leaf) "Missing binary: $rel"
        $item = Get-Item -LiteralPath $full
        $actualSize = [int64]$item.Length
        Assert-True ($actualSize -eq $expectedSize) "Size mismatch for ${rel}: expected $expectedSize, got $actualSize"
        $actualHash = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToUpperInvariant()
        Assert-True ($actualHash -eq $expectedHash) "SHA-256 mismatch for ${rel}: expected $expectedHash, got $actualHash"
    }
}

# ---------------------------------------------------------------- 2. licenses

Invoke-Check 'License files exist and are non-empty' {
    $licenses = @(
        'LICENSE',
        'licenses/LICENSE-goodbyedpi.txt',
        'licenses/LICENSE-windivert.txt',
        'voice/licenses/LICENSE-zapret.txt',
        'voice/licenses/LICENSE-cygwin.txt',
        'gui/assets/OFL.txt'
    )
    foreach ($rel in $licenses) {
        $full = Join-Path $script:Root ($rel -replace '/', '\')
        Assert-True (Test-Path -LiteralPath $full -PathType Leaf) "Missing license file: $rel"
        $length = (Get-Item -LiteralPath $full).Length
        Assert-True ($length -gt 0) "License file is empty: $rel"
    }
}

# ---------------------------------------------------------------- 3. batch scripts

Invoke-Check 'Batch scripts exist with CRLF line endings' {
    $expectedCmd = @(
        'profiles.cmd',
        'quick_start.cmd',
        'service_install.cmd',
        'service_remove.cmd',
        'valsync_nile.cmd',
        'voice_profiles.cmd'
    )
    foreach ($name in $expectedCmd) {
        $full = Join-Path $script:Root $name
        Assert-True (Test-Path -LiteralPath $full -PathType Leaf) "Missing batch script: $name"
    }
    $cmdFiles = @(Get-ChildItem -LiteralPath $script:Root -Filter '*.cmd' -File)
    Assert-True ($cmdFiles.Count -gt 0) 'No .cmd files found'
    foreach ($file in $cmdFiles) {
        $bytes = [System.IO.File]::ReadAllBytes($file.FullName)
        $hasCrlf = $false
        for ($i = 0; $i -lt $bytes.Length; $i++) {
            if ($bytes[$i] -eq 10) {
                Assert-True ($i -gt 0 -and $bytes[$i - 1] -eq 13) "Lone LF at byte $i in $($file.Name)"
                $hasCrlf = $true
            }
            elseif ($bytes[$i] -eq 13) {
                Assert-True (($i + 1) -lt $bytes.Length -and $bytes[$i + 1] -eq 10) "Lone CR at byte $i in $($file.Name)"
            }
        }
        Assert-True $hasCrlf "No CRLF line endings found in $($file.Name)"
    }
}

Invoke-Check 'Batch scripts require administrator (net session)' {
    foreach ($name in @('quick_start.cmd', 'valsync_nile.cmd', 'service_install.cmd', 'service_remove.cmd')) {
        $full = Join-Path $script:Root $name
        Assert-True (Test-Path -LiteralPath $full -PathType Leaf) "Missing batch script: $name"
        $text = [System.IO.File]::ReadAllText($full)
        Assert-True ($text -match '(?im)\bnet\s+session\b') "$name does not contain 'net session'"
    }
}

Invoke-Check 'service_remove.cmd removes WinDivert, WinDivert1.4, and WinDivert14 drivers' {
    $full = Join-Path $script:Root 'service_remove.cmd'
    Assert-True (Test-Path -LiteralPath $full -PathType Leaf) 'Missing service_remove.cmd'
    $text = [System.IO.File]::ReadAllText($full)
    Assert-True ($text -match '(?m)"WinDivert"(?!\d|\.)') 'service_remove.cmd does not reference exact service "WinDivert"'
    Assert-True ($text -match '(?m)"WinDivert1\.4"') 'service_remove.cmd does not reference exact service "WinDivert1.4"'
    Assert-True ($text -match '(?m)"WinDivert14"') 'service_remove.cmd does not reference exact service "WinDivert14"'
}

Invoke-Check 'service_install.cmd configures sc failure and failureflag for both services' {
    $full = Join-Path $script:Root 'service_install.cmd'
    Assert-True (Test-Path -LiteralPath $full -PathType Leaf) 'Missing service_install.cmd'
    $text = [System.IO.File]::ReadAllText($full)
    Assert-True ($text -match '(?im)\bsc\s+failure\s+"ValSync"(?=\s)') 'service_install.cmd missing sc failure for ValSync'
    Assert-True ($text -match '(?im)\bsc\s+failureflag\s+"ValSync"\s+1(?=\s|$)') 'service_install.cmd missing sc failureflag for ValSync'
    Assert-True ($text -match '(?im)\bsc\s+failure\s+"ValSync-Voice"(?=\s)') 'service_install.cmd missing sc failure for ValSync-Voice'
    Assert-True ($text -match '(?im)\bsc\s+failureflag\s+"ValSync-Voice"\s+1(?=\s|$)') 'service_install.cmd missing sc failureflag for ValSync-Voice'
}

# ---------------------------------------------------------------- 4. build

if (-not $SkipBuild) {
    Invoke-Check 'Build preview (gui/build.ps1 -Preview)' {
        $build = Join-Path $script:Root 'gui\build.ps1'
        Assert-True (Test-Path -LiteralPath $build -PathType Leaf) "Missing $build"
        & $build -Preview | Out-Null
        Assert-True (Test-Path -LiteralPath $script:PreviewExe -PathType Leaf) 'Missing gui/obj/VALSYNC-Nile-preview.exe'
    }
    Invoke-Check 'Build release (gui/build.ps1)' {
        $build = Join-Path $script:Root 'gui\build.ps1'
        Assert-True (Test-Path -LiteralPath $build -PathType Leaf) "Missing $build"
        & $build | Out-Null
        Assert-True (Test-Path -LiteralPath $script:DistExe -PathType Leaf) 'Missing dist/VALSYNC-Nile.exe'
    }
}

# ---------------------------------------------------------------- 5. EXE metadata and version sync

Invoke-Check 'EXE metadata and version sync' {
    Assert-True (Test-Path -LiteralPath $script:DistExe -PathType Leaf) 'Missing dist/VALSYNC-Nile.exe (run without -SkipBuild)'
    $vi = (Get-Item -LiteralPath $script:DistExe).VersionInfo
    Assert-True ($vi.ProductName -eq 'VALSYNC Nile') "ProductName expected 'VALSYNC Nile', got '$($vi.ProductName)'"
    Assert-True (-not [string]::IsNullOrWhiteSpace($vi.FileDescription)) 'FileDescription is empty'

    $csPath = Join-Path $script:Root 'gui\ValSyncNile.cs'
    Assert-True (Test-Path -LiteralPath $csPath -PathType Leaf) 'Missing gui/ValSyncNile.cs'
    $csText = [System.IO.File]::ReadAllText($csPath)
    if ($csText -notmatch 'const\s+string\s+Version\s*=\s*"([^"]+)"') {
        throw 'Could not find Engine.Version in gui/ValSyncNile.cs'
    }
    $engineVersion = $Matches[1]

    $manifestPath = Join-Path $script:Root 'gui\app.manifest'
    Assert-True (Test-Path -LiteralPath $manifestPath -PathType Leaf) 'Missing gui/app.manifest'
    $manifestText = [System.IO.File]::ReadAllText($manifestPath)
    if ($manifestText -notmatch '<assemblyIdentity\b[^>]*\bversion\s*=\s*"([^"]+)"') {
        throw 'Could not find assemblyIdentity version in gui/app.manifest'
    }
    $manifestVersion = $Matches[1]
    Assert-True ($manifestText -match 'level="requireAdministrator"') 'gui/app.manifest missing requireAdministrator execution level'

    $fileVersion = ConvertTo-FourPartVersion $vi.FileVersion
    $expectedVersion = ConvertTo-FourPartVersion $engineVersion
    $manifestNormalized = ConvertTo-FourPartVersion $manifestVersion
    Assert-True ($fileVersion.Length -gt 0) 'EXE FileVersion is empty'
    Assert-True ($fileVersion -eq $expectedVersion) "FileVersion '$($vi.FileVersion)' does not match Engine.Version '$engineVersion'"
    Assert-True ($manifestNormalized -eq $expectedVersion) "app.manifest version '$manifestVersion' does not match Engine.Version '$engineVersion'"
}

# ---------------------------------------------------------------- 6. self-test and profile parity

Invoke-Check 'Self-test runs' {
    Assert-True (Test-Path -LiteralPath $script:PreviewExe -PathType Leaf) 'Missing gui/obj/VALSYNC-Nile-preview.exe (run without -SkipBuild)'
    $tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ('valsync-selftest-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
    try {
        $outFile = Join-Path $tmpDir 'selftest.txt'
        Invoke-Process -FilePath $script:PreviewExe -Arguments @('--selftest', $outFile) | Out-Null
        Assert-True (Test-Path -LiteralPath $outFile -PathType Leaf) 'Self-test did not create its output file'
        $script:SelfTestText = [System.IO.File]::ReadAllText($outFile)
        Assert-True ($script:SelfTestText.Length -gt 0) 'Self-test output is empty'
    }
    finally {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Invoke-Check 'Embedded resources present' {
    $parsed = Get-ParsedSelfTest
    $required = @(
        'engine/x86/goodbyedpi.exe',
        'engine/x86/WinDivert.dll',
        'engine/x86/WinDivert32.sys',
        'engine/x86/WinDivert64.sys',
        'engine/x86_64/goodbyedpi.exe',
        'engine/x86_64/WinDivert.dll',
        'engine/x86_64/WinDivert64.sys',
        'engine/voice/winws.exe',
        'engine/voice/cygwin1.dll',
        'engine/voice/WinDivert.dll',
        'engine/voice/WinDivert64.sys',
        'engine/voice/windivert.filter/windivert_part.discord_media.txt',
        'engine/voice/windivert.filter/windivert_part.stun.txt',
        'engine/voice/windivert.filter/windivert_part.wireguard.txt',
        'engine/egypt-blacklist.txt',
        'engine/licenses/LICENSE-valsync-nile.txt',
        'engine/licenses/LICENSE-goodbyedpi.txt',
        'engine/licenses/LICENSE-windivert.txt',
        'engine/licenses/LICENSE-fonts-OFL.txt',
        'engine/voice/licenses/LICENSE-zapret.txt',
        'engine/voice/licenses/LICENSE-cygwin.txt',
        'font/display.ttf',
        'font/ui.ttf',
        'font/ui-strong.ttf',
        'img/logo.png'
    )
    foreach ($name in $required) {
        Assert-True ($parsed.Resources -contains $name) "Missing embedded resource: $name"
    }
}

Invoke-Check 'Website profiles match between GUI and profiles.cmd (web 1..6)' {
    $parsed = Get-ParsedSelfTest
    $webKeys = @($parsed.Web.Keys | Sort-Object)
    Assert-True ($webKeys.Count -eq 6) "Expected 6 website profiles from selftest, got $($webKeys.Count)"
    $first = ConvertFrom-SelfTestBinPath $parsed.Web[1]
    $engineDir = Split-Path -Parent (Split-Path -Parent $first.Exe)
    foreach ($n in 1..6) {
        Assert-True ($parsed.Web.ContainsKey($n)) "Selftest is missing web profile $n"
        $bin = ConvertFrom-SelfTestBinPath $parsed.Web[$n]
        $exeNorm = Normalize-EnginePaths $bin.Exe $engineDir
        $exeOk = ($exeNorm -eq '<ENGINE>/x86/goodbyedpi.exe') -or ($exeNorm -eq '<ENGINE>/x86_64/goodbyedpi.exe')
        Assert-True $exeOk "web $n uses unexpected executable: $($bin.Exe)"
        $cmdArgs = Get-CmdProfileValue -ScriptName 'profiles.cmd' -VariableName 'GDPI_ARGS' -Profile $n
        $expected = Normalize-EnginePaths $cmdArgs.Trim() $engineDir
        $actual = Normalize-EnginePaths $bin.Args.Trim() $engineDir
        Assert-True ($expected -ceq $actual) "web $n args mismatch: batch='$expected' selftest='$actual'"
    }
}

Invoke-Check 'Voice profiles match between GUI and voice_profiles.cmd (voice 1..2)' {
    $parsed = Get-ParsedSelfTest
    $voiceKeys = @($parsed.Voice.Keys | Sort-Object)
    Assert-True ($voiceKeys.Count -eq 2) "Expected 2 voice profiles from selftest, got $($voiceKeys.Count)"
    $firstWeb = ConvertFrom-SelfTestBinPath $parsed.Web[1]
    $engineDir = Split-Path -Parent (Split-Path -Parent $firstWeb.Exe)
    foreach ($n in 1..2) {
        Assert-True ($parsed.Voice.ContainsKey($n)) "Selftest is missing voice profile $n"
        $bin = ConvertFrom-SelfTestBinPath $parsed.Voice[$n]
        $exeNorm = Normalize-EnginePaths $bin.Exe $engineDir
        Assert-True ($exeNorm -eq '<ENGINE>/voice/winws.exe') "voice $n uses unexpected executable: $($bin.Exe)"
        $cmdArgs = Get-CmdProfileValue -ScriptName 'voice_profiles.cmd' -VariableName 'VOICE_ARGS' -Profile $n
        $expected = Normalize-EnginePaths $cmdArgs.Trim() $engineDir
        $actual = Normalize-EnginePaths $bin.Args.Trim() $engineDir
        Assert-True ($expected -ceq $actual) "voice $n args mismatch: batch='$expected' selftest='$actual'"
    }
}

# ---------------------------------------------------------------- 7. UI preview smoke test

Invoke-Check 'UI preview renders valid PNGs (en/ar x off/on/busy)' {
    Assert-True (Test-Path -LiteralPath $script:PreviewExe -PathType Leaf) 'Missing gui/obj/VALSYNC-Nile-preview.exe (run without -SkipBuild)'
    Add-Type -AssemblyName System.Drawing
    $tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ('valsync-preview-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $tmpDir | Out-Null
    try {
        foreach ($lang in @('en', 'ar')) {
            foreach ($state in @('off', 'on', 'busy')) {
                $png = Join-Path $tmpDir ("preview-$lang-$state.png")
                Invoke-Process -FilePath $script:PreviewExe -Arguments @('--preview', $png, $lang, $state) | Out-Null
                Assert-True (Test-Path -LiteralPath $png -PathType Leaf) "Preview did not create $png"
                $item = Get-Item -LiteralPath $png
                Assert-True ($item.Length -gt 5120) "Preview PNG too small ($($item.Length) bytes): $lang/$state"
                $bytes = [System.IO.File]::ReadAllBytes($png)
                Assert-True ($bytes.Length -ge 4) "Preview PNG is truncated: $lang/$state"
                Assert-True (($bytes[0] -eq 0x89) -and ($bytes[1] -eq 0x50) -and ($bytes[2] -eq 0x4E) -and ($bytes[3] -eq 0x47)) "Invalid PNG signature: $lang/$state"
                $img = [System.Drawing.Image]::FromFile($png)
                try {
                    Assert-True ($img.Width -ge 400 -and $img.Height -ge 650) "Unexpected PNG dimensions ($($img.Width)x$($img.Height)): $lang/$state"
                }
                finally {
                    $img.Dispose()
                }
            }
        }
    }
    finally {
        Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- summary

Write-Host ''
if ($script:Failures.Count -eq 0) {
    Write-Host ("All checks passed ({0})." -f $script:Passed) -ForegroundColor Green
    exit 0
}

Write-Host ("{0} check(s) failed, {1} passed:" -f $script:Failures.Count, $script:Passed) -ForegroundColor Red
foreach ($failure in $script:Failures) {
    Write-Host ("  - " + $failure) -ForegroundColor Red
}
exit 1
