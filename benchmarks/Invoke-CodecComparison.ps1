param(
    [string[]]$Format = @('all'),
    [string]$Case,
    [ValidateRange(0, 63)][int]$Cpu,
    [ValidateRange(3, 100)][int]$Rounds = 3,
    [ValidateRange(10, 100000)][int]$Runs = 128,
    [Parameter(Mandatory)][string]$Output,
    [string]$Reference = (Join-Path $PSScriptRoot '../artifacts/benchmarks-native/radicom-native-bench.exe'),
    [string]$CompareTo,
    [switch]$ReferenceFirst,
    [switch]$FrameTiming
)

function Assert-ComparisonFixtures($Directory, $Manifest) {
    $expected = @(Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json)
    if (@(Get-ChildItem -LiteralPath $Directory -Filter '*.dcm').Count -ne $expected.Count) {
        throw 'The built comparison corpus does not match the frozen fixture manifest. Rebuild Release.'
    }
    foreach ($fixture in $expected) {
        $path = Join-Path $Directory $fixture.Name
        if (-not (Test-Path -LiteralPath $path) -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $fixture.Sha256) {
            throw "Missing or changed comparison fixture: $($fixture.Name)"
        }
    }
}

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$executable = Join-Path $PSScriptRoot 'fo-dicom.PureCodecs.Benchmarks/bin/Release/net10.0/fo-dicom.PureCodecs.Benchmarks.dll'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the benchmark project in Release first.' }
if (-not (Test-Path -LiteralPath $Reference -PathType Leaf)) { throw 'Build the C++ worker with benchmarks/reference/build.ps1 first.' }
$native = (Resolve-Path -LiteralPath $Reference).Path
$nativeLibrary = Join-Path (Split-Path $native) 'Dicom.Native.dll'
if (-not (Test-Path -LiteralPath $nativeLibrary -PathType Leaf)) { throw 'Keep Dicom.Native.dll beside radicom-native-bench.exe.' }
$manifest = Join-Path $PSScriptRoot 'fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/hashes.json'
Assert-ComparisonFixtures (Join-Path (Split-Path $executable) 'ComparisonFixtures') $manifest
$pinCpu = $PSBoundParameters.ContainsKey('Cpu')
if (Test-Path -LiteralPath $Output) { throw "Choose a new output directory: $Output" }
$settings = [ordered]@{
    Boundary = 'In-memory PureCodecs and radicom-codecs C++ frame codecs'
    TimingStatistic = 'Median of per-round medians'
    Architecture = [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
    OsVersion = [Environment]::OSVersion.Version.ToString()
    Processor = (Get-ItemProperty 'HKLM:/HARDWARE/DESCRIPTION/System/CentralProcessor/0' -Name ProcessorNameString).ProcessorNameString.Trim()
    AvailableCpuMask = [System.Diagnostics.Process]::GetCurrentProcess().ProcessorAffinity.ToInt64().ToString('X')
    Cpu = if ($pinCpu) { $Cpu } else { $null }
    PowerPlan = (powercfg /getactivescheme | Out-String).Trim()
    DotnetRuntimes = @(dotnet --list-runtimes)
    TieredCompilation = '0'
    JpegSimd = 'default'
    Rounds = $Rounds
    RunsPerRound = $Runs
    ReferenceFirst = $ReferenceFirst.IsPresent
    Formats = $Format
    Case = $Case
    FixtureManifestSha256 = (Get-FileHash -LiteralPath $manifest).Hash
    ReferenceSha256 = (Get-FileHash -LiteralPath $native).Hash
    ReferenceLibrarySha256 = (Get-FileHash -LiteralPath $nativeLibrary).Hash
}
if ($CompareTo) {
    $baseline = Get-Content -LiteralPath $CompareTo -Raw | ConvertFrom-Json
    foreach ($setting in $settings.Keys) {
        $expected = ConvertTo-Json -InputObject $baseline.Settings.$setting -Compress
        $actual = ConvertTo-Json -InputObject $settings[$setting] -Compress
        if ($actual -cne $expected) { throw "Benchmark setting differs from baseline: $setting" }
    }
}
$root = [System.IO.Directory]::CreateDirectory($Output).FullName
Copy-Item -LiteralPath $manifest -Destination (Join-Path $root 'fixtures.json')
$environment = [ordered]@{
    DOTNET_TieredCompilation = '0'
    COMPlus_TieredCompilation = $null
    JSIMD_FORCENONE = $null
    JSIMD_FORCESSE2 = $null
    JSIMD_FORCEAVX2 = $null
    JSIMD_NOHUFFENC = $null
}
$previousEnvironment = @{}
$batches = @()
$failures = @()
$sourceQualityFailures = @()
$sourceQualityCases = @{}

function Get-Median($Values) {
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

Push-Location $repo
try {
    foreach ($name in $environment.Keys) {
        $previousEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $environment[$name])
    }
    [pscustomobject]@{
        Settings = $settings
        StartingRevision = (git rev-parse HEAD)
    } | ConvertTo-Json | Set-Content (Join-Path $root 'host.json')
    for ($round = 1; $round -le $Rounds; $round++) {
        foreach ($syntax in $Format) {
            $directory = Join-Path $root "$syntax-$round"
            $arguments = @($executable, '--compare-native', $native, '--runs', $Runs, '--output', $directory)
            if ($syntax -ne 'all') { $arguments += @('--format', $syntax) }
            if ($pinCpu) { $arguments += @('--cpu', $Cpu) }
            if ($Case) { $arguments += @('--case', $Case) }
            if (($round % 2 -eq 0) -xor $ReferenceFirst.IsPresent) { $arguments += '--reference-first' }
            if ($FrameTiming) { $arguments += '--frame-timing' }
            & dotnet @arguments 2>&1 | Tee-Object -FilePath (Join-Path $root "$syntax-$round.log") | Write-Host
            $runExit = $LASTEXITCODE
            $report = Join-Path $directory 'frames.jsonl'
            if (-not (Test-Path $report)) { throw "Missing comparison report: $report" }
            $failureCountBeforeRound = $failures.Count
            $qualityCountBeforeRound = $sourceQualityFailures.Count
            foreach ($row in (Get-Content $report | ConvertFrom-Json)) {
                if ($row.Error) {
                    $failures += "${syntax}/${round}/$($row.Name): $($row.Error)"
                    continue
                }
                if ($null -ne $row.PureMs) {
                    $batches += [pscustomobject]@{ Format = $row.Format; Name = $row.Name; Operation = $row.Operation
                        Worker = 'pure'; Milliseconds = $row.PureMs; Runs = $Runs; Round = $round }
                    $batches += [pscustomobject]@{ Format = $row.Format; Name = $row.Name; Operation = $row.Operation
                        Worker = 'reference'; Milliseconds = $row.NativeMs; Runs = $Runs; Round = $round }
                }
                if ($row.Binary.FirstDifference -ne $null) {
                    $failures += "${syntax}/${round}/$($row.Name)/$($row.Operation): encoded or decoded bytes differ"
                }
                if ($null -ne $row.SourceLimit -and $row.SourceMaximumError -gt $row.SourceLimit) {
                    $sourceQualityCases["$($row.Format)/$($row.Name)"] = $true
                    $sourceQualityFailures += "${syntax}/${round}/$($row.Name)/$($row.Operation): source maximum error " +
                        "$($row.SourceMaximumError) exceeds $($row.SourceLimit)"
                }
                if ($row.SourceLimit -eq 0 -and $row.SourceBytesEqual -eq $false) {
                    $failures += "${syntax}/${round}/$($row.Name)/$($row.Operation): lossless decode changed source bytes"
                }
            }
            if ($runExit -ne 0 -and $failures.Count -eq $failureCountBeforeRound -and
                $sourceQualityFailures.Count -eq $qualityCountBeforeRound) {
                $failures += "${syntax}/${round}: comparison exited $runExit without a row-level failure"
            }
        }
    }

    $summary = foreach ($group in ($batches | Group-Object Format, Name, Operation)) {
        $row = $group.Group[0]
        $medians = @{}
        foreach ($side in 'pure', 'reference') {
            $sideBatches = @($group.Group | Where-Object Worker -eq $side)
            if ($sideBatches.Count -ne $Rounds) { $failures += "Missing batches: $($group.Name)/$side" }
            $medians[$side] = Get-Median $sideBatches.Milliseconds
        }
        $ratio = $medians.pure / $medians.reference
        $limit = if ($row.Format -like 'jpeg_*') { 1.10 } else { 1.20 }
        $roundRatios = @($group.Group | Group-Object Round | ForEach-Object {
            $a = ($_.Group | Where-Object Worker -eq 'pure' | Measure-Object Milliseconds -Average).Average
            $b = ($_.Group | Where-Object Worker -eq 'reference' | Measure-Object Milliseconds -Average).Average
            $a / $b
        })
        $range = $roundRatios | Measure-Object -Minimum -Maximum
        $status = if ($sourceQualityCases.ContainsKey("$($row.Format)/$($row.Name)")) { 'diagnostic' }
            elseif ($ratio -gt $limit) { 'slow' }
            elseif ($ratio -ge $limit * 0.97 -or ($range.Minimum -le $limit -and $range.Maximum -gt $limit)) { 'retest' }
            else { 'ok' }
        [pscustomobject]@{
            Format = $row.Format; Name = $row.Name; Operation = $row.Operation
            PureMedianMs = $medians.pure; ReferenceMedianMs = $medians.reference
            Ratio = $ratio; Limit = $limit; MinimumRoundRatio = $range.Minimum; MaximumRoundRatio = $range.Maximum
            Status = $status
        }
    }
    $summary | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $root 'summary.json')
    $failures | Set-Content (Join-Path $root 'failures.txt')
    $sourceQualityFailures | Set-Content (Join-Path $root 'source-quality.txt')
    $summary | Format-Table Format, Name, Operation, Ratio, Status | Out-Host
    if ($failures.Count) { Write-Warning "$($failures.Count) validation failures; inspect failures.txt. Stage remains open." }
    if ($sourceQualityFailures.Count) { Write-Warning "$($sourceQualityFailures.Count) source quality checks failed. See source-quality.txt." }
    if ($failures.Count -or @($summary | Where-Object Status -ne 'ok').Count) { exit 1 }
}
finally {
    foreach ($name in $previousEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $previousEnvironment[$name])
    }
    Pop-Location
}
