param([Parameter(Mandatory=$true)][string]$SourceRoot)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $SourceRoot).Path
$pin='7afcbb323c9fd9445d5452856b18b1d732d2dccd'
$head=(& git -C $root rev-parse HEAD).Trim()
if($LASTEXITCODE -ne 0 -or $head -ne $pin){throw 'Source pin mismatch'}
$original=(& git -C $root show ($pin+':Directory.Packages.props')) -join "`n"
if($LASTEXITCODE -ne 0){throw 'Cannot read pinned central package definitions'}
$expected=$original.Replace('<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>',"<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>`n    <CentralPackageTransitivePinningEnabled>true</CentralPackageTransitivePinningEnabled>").Replace('<PackageVersion Include="SixLabors.ImageSharp" Version="[3.1.12]" />','<PackageVersion Include="SixLabors.ImageSharp" Version="[3.2.0]" />').Replace('<PackageVersion Include="Newtonsoft.Json"',"<PackageVersion Include=`"Microsoft.Bcl.Memory`" Version=`"[9.0.14]`" />`n    <PackageVersion Include=`"Newtonsoft.Json`"")
if($expected -eq $original){throw 'Patch anchors absent'}
$path=Join-Path $root 'Directory.Packages.props'
$current=(Get-Content -LiteralPath $path -Raw).Replace("`r`n","`n").TrimEnd()
if($current -ne $original.TrimEnd() -and $current -ne $expected.TrimEnd()){throw 'Unexpected source modifications; refusing overwrite'}
[IO.File]::WriteAllText($path,$expected+"`n",[Text.UTF8Encoding]::new($false))
$record=[ordered]@{Schema='mapkit-security-overrides/1';UpstreamCommit=$pin;ModifiedFile='Directory.Packages.props';ModifiedSha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant();Changes=@('Microsoft.Bcl.Memory9.0.0 transitive -> exact9.0.14','SixLabors.ImageSharp exact3.1.12 -> exact3.2.0');Advisories=@('GHSA-73j8-2gch-69rq','GHSA-gwg2-r3hj-4w44','GHSA-j3p4-wp97-rph4','GHSA-j9gm-c75j-xc9q');BuildVerified=$false;RuntimeVerified=$false}
$record|ConvertTo-Json -Depth 4|Set-Content -LiteralPath (Join-Path $root 'mapkit-security-overrides.json')
$record|ConvertTo-Json -Depth 4
