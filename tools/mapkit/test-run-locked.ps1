# Pure guard tests: no exporter, game, archive or GPU access.
$ErrorActionPreference='Stop'
$tokens=$null;$errors=$null
$ast=[System.Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'run-locked.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw ($errors|Out-String)}
foreach($name in @('GameRunning','QuoteArgument')) {
 $node=$ast.Find({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
 Invoke-Expression $node.Extent.Text
}
if((QuoteArgument '') -ne '""'){throw 'empty arg'}
if((QuoteArgument 'a b') -ne '"a b"'){throw 'space arg'}
if((QuoteArgument 'C:\out\') -ne '"C:\out\\"'){throw 'trailing slash'}
if((QuoteArgument 'a"b') -ne '"a\"b"'){throw 'quote arg'}
function Get-Process { [pscustomobject]@{ProcessName='Valorant-MVM'}; [pscustomobject]@{ProcessName='VALORANT Studio'} }
if(GameRunning){throw 'Studio falsely classified as game'}
function Get-Process { [pscustomobject]@{ProcessName='VALORANT-Win64-Shipping'} }
if(!(GameRunning)){throw 'Shipping game not detected'}
function Get-Process { throw 'process enumeration failed' }
$failed=$false;try {GameRunning}catch{$failed=$true}
if(!$failed){throw 'process enumeration must fail closed'}
'PASS: 7 guard quoting/process tests (no child process launched)'
