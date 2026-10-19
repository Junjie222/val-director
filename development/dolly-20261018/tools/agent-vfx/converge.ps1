# Repeats (export the newest bundle's dependency job -> rebuild the bundle) until nothing new can be resolved. Each export takes the
# machine-wide mutex through run-exports.ps1/run-locked.ps1; existing outputs are never overwritten. Usage: .\converge.ps1 -From f5 -Start 5
param([Parameter(Mandatory)][string]$From,[int]$Start=5,[int]$MaxRounds=4)
$ErrorActionPreference='Stop';$P=$PSScriptRoot;$py="$env:LOCALAPPDATA\Programs\Python\Python312\python.exe"
$tag=$From;$previous=[int]::MaxValue
for($i=$Start;$i -lt $Start+$MaxRounds;$i++){
 $missing=@((Get-Content "$P\source-vfx-$tag\missing.json" -Raw|ConvertFrom-Json).PSObject.Properties).Count
 $items=(Get-Content "$P\source-vfx-$tag\deps-job.json" -Raw|ConvertFrom-Json).items.Count
 "round r$i from $tag missing=$missing items=$items"
 if($items -eq 0 -or $missing -ge $previous){break};$previous=$missing
 $job="export-deps-r$i";Copy-Item "$P\source-vfx-$tag\deps-job.json" "$P\jobs\$job.json" -Force
 if(-not (Test-Path "$P\export-agents\$job")){& "$P\run-exports.ps1" -Jobs $job -Prefix export-deps-}
 $tag="f$($i+1)";if(-not (Test-Path "$P\source-vfx-$tag")){& $py -B "$P\build_native_vfx.py" $tag}
}
"CONVERGED $tag"
