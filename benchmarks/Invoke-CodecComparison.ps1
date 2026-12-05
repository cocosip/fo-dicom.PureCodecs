param(
    [string[]]$Format = @('rle', 'jpeg_baseline', 'jpeg_process2_4', 'jpeg_lossless_14', 'jpeg_lossless_sv1',
        'jpegls_lossless', 'jpegls_near_lossless', 'j2k_lossless', 'j2k_lossy',
        'htj2k_lossless', 'htj2k_lossless_rpcl', 'htj2k_lossy'),
    [string]$Case,
    [ValidateRange(0, 63)][int]$Cpu,
    [ValidateRange(3, 100)][int]$Rounds = 3,
    [ValidateRange(10, 100000)][int]$Runs = 63,
    [Parameter(Mandatory)][string]$Output,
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
if (-not $PSBoundParameters.ContainsKey('Rounds') -and @($Format -like 'jpeg_*').Count -gt 0) {
    $Rounds = 7
}
$repo = Split-Path $PSScriptRoot -Parent
$executable = Join-Path $PSScriptRoot 'fo-dicom.PureCodecs.Benchmarks/bin/Release/net10.0/fo-dicom.PureCodecs.Benchmarks.dll'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Build the benchmark project in Release first.' }
$manifest = Join-Path $PSScriptRoot 'fo-dicom.PureCodecs.Benchmarks/ComparisonFixtures/hashes.json'
Assert-ComparisonFixtures (Join-Path (Split-Path $executable) 'ComparisonFixtures') $manifest
if (-not $PSBoundParameters.ContainsKey('Cpu')) {
    $mask = [System.Diagnostics.Process]::GetCurrentProcess().ProcessorAffinity.ToInt64()
    $available = @(0..63 | Where-Object { ($mask -band (1L -shl $_)) -ne 0 })
    $Cpu = $available[[Math]::Max(0, $available.Count - 2)]
}
if (Test-Path -LiteralPath $Output) { throw "Choose a new output directory: $Output" }
$root = [System.IO.Directory]::CreateDirectory($Output).FullName
Copy-Item -LiteralPath $manifest -Destination (Join-Path $root 'fixtures.json')
$previousTiering = $env:DOTNET_TieredCompilation
$env:DOTNET_TieredCompilation = '0'
$batches = @()
$failures = @()

function Get-Median($Values) {
    $sorted = @($Values | Sort-Object)
    $middle = [int][Math]::Floor($sorted.Count / 2)
    if ($sorted.Count % 2) { return $sorted[$middle] }
    return ($sorted[$middle - 1] + $sorted[$middle]) / 2
}

Push-Location $repo
try {
    [pscustomobject]@{
        Cpu = $Cpu; Rounds = $Rounds; MinimumRunsPerBatch = $Runs
        Architecture = [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
        TieredCompilation = $env:DOTNET_TieredCompilation
        PowerPlan = (powercfg /getactivescheme | Out-String).Trim()
        StartingRevision = (git rev-parse HEAD)
        Boundary = 'IDicomCodec'
    } | ConvertTo-Json | Set-Content (Join-Path $root 'host.json')
    foreach ($syntax in $Format) {
        for ($round = 1; $round -le $Rounds; $round++) {
            $directory = Join-Path $root "$syntax-$round"
            $arguments = @($executable, '--compare', '--full', '--format', $syntax,
                '--cpu', $Cpu, '--runs', $Runs, '--output', $directory)
            if ($Case) { $arguments += @('--case', $Case) }
            if (($round % 2 -eq 0) -xor $ReferenceFirst.IsPresent) { $arguments += '--reference-first' }
            if ($FrameTiming) { $arguments += '--frame-timing' }
            & dotnet @arguments 2>&1 | Tee-Object -FilePath (Join-Path $root "$syntax-$round.log") | Write-Host
            $runExit = $LASTEXITCODE
            if ($runExit -ne 0) { $failures += "${syntax}/${round}: comparison exit $runExit" }
            $report = Join-Path $directory 'comparison.jsonl'
            if (-not (Test-Path $report)) { throw "Missing comparison report: $report" }
            foreach ($row in (Get-Content $report | ConvertFrom-Json)) {
                if ($row.Error) { $failures += "${syntax}/${round}/$($row.Name): $($row.Error)" }
            }
            foreach ($batch in (Get-Content (Join-Path $directory 'batches.jsonl') | ConvertFrom-Json)) {
                $batch | Add-Member NoteProperty Round $round
                $batches += $batch
            }
        }
    }

    $summary = foreach ($group in ($batches | Group-Object Format, Name, Operation)) {
        $row = $group.Group[0]
        $means = @{}
        $medians = @{}
        foreach ($side in 'pure', 'reference') {
            $sideBatches = @($group.Group | Where-Object Worker -eq $side)
            if ($sideBatches.Count -ne 2 * $Rounds) { $failures += "Missing batches: $($group.Name)/$side" }
            $operations = ($sideBatches | Measure-Object Runs -Sum).Sum
            $means[$side] = ($sideBatches | ForEach-Object { $_.Milliseconds * $_.Runs } | Measure-Object -Sum).Sum / $operations
            $roundMeans = @($sideBatches | Group-Object Round | ForEach-Object {
                ($_.Group | Measure-Object Milliseconds -Average).Average
            })
            $medians[$side] = Get-Median $roundMeans
        }
        $weightedMean = $row.Operation -eq 'encode' -and $row.Format -notlike 'jpeg_*'
        $ratio = if ($weightedMean) { $means.pure / $means.reference } else { $medians.pure / $medians.reference }
        $limit = $row.Limit
        $roundRatios = @($group.Group | Group-Object Round | ForEach-Object {
            $a = ($_.Group | Where-Object Worker -eq 'pure' | Measure-Object Milliseconds -Average).Average
            $b = ($_.Group | Where-Object Worker -eq 'reference' | Measure-Object Milliseconds -Average).Average
            $a / $b
        })
        $range = $roundRatios | Measure-Object -Minimum -Maximum
        $pairRatios = @($group.Group | Group-Object Round | ForEach-Object {
            $pure = @($_.Group | Where-Object Worker -eq 'pure')
            $reference = @($_.Group | Where-Object Worker -eq 'reference')
            for ($index = 0; $index -lt [Math]::Min($pure.Count, $reference.Count); $index++) {
                $pure[$index].Milliseconds / $reference[$index].Milliseconds
            }
        })
        $pairRange = $pairRatios | Measure-Object -Minimum -Maximum
        $status = if ($ratio -gt $limit) { 'slow' }
            elseif ($ratio -ge $limit * 0.97 -or ($pairRange.Minimum -le $limit -and $pairRange.Maximum -gt $limit)) { 'retest' }
            else { 'ok' }
        [pscustomobject]@{
            Format = $row.Format; Name = $row.Name; Operation = $row.Operation
            PureMeanMs = $means.pure; ReferenceMeanMs = $means.reference
            PureMedianMs = $medians.pure; ReferenceMedianMs = $medians.reference
            Ratio = $ratio; Limit = $limit; MinimumRoundRatio = $range.Minimum; MaximumRoundRatio = $range.Maximum
            MinimumPairedBatchRatio = $pairRange.Minimum; MaximumPairedBatchRatio = $pairRange.Maximum
            Status = $status
        }
    }
    $summary | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $root 'summary.json')
    $failures | Set-Content (Join-Path $root 'failures.txt')
    $summary | Format-Table Format, Name, Operation, Ratio, Status | Out-Host
    if ($failures.Count) { Write-Warning "$($failures.Count) validation failures; inspect failures.txt. Stage remains open." }
    if ($failures.Count -or @($summary | Where-Object Status -ne 'ok').Count) { exit 1 }
}
finally {
    $env:DOTNET_TieredCompilation = $previousTiering
    Pop-Location
}
