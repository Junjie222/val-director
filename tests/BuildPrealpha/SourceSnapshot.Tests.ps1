$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot '../../tools/Build-Prealpha.ps1'
$tokens=$null; $errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
if($errors.Count){throw ($errors|Out-String)}
$fn=$ast.Find({param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Assert-UnchangedSource'},$true)
if(!$fn){throw 'Production source-snapshot guard is missing.'}
. ([scriptblock]::Create($fn.Extent.Text))
$before=[ordered]@{revision='abc';files=@([ordered]@{path='x.cs';sha256='aaa'})}
Assert-UnchangedSource $before $before
$changed=@(
 [ordered]@{revision='def';files=$before.files},
 [ordered]@{revision='abc';files=@([ordered]@{path='x.cs';sha256='bbb'})},
 [ordered]@{revision='abc';files=@()},
 [ordered]@{revision='abc';files=@($before.files)+@([ordered]@{path='new.cs';sha256='ccc'})}
)
foreach($after in $changed){
 $rejected=$false
 try { Assert-UnchangedSource $before $after }
 catch { $rejected=$_.Exception.Message -like 'Source changed*' }
 if(!$rejected){throw 'Changed source was not rejected.'}
}
'Source snapshot guard: 5 checks passed (stable, revision, content, deletion, addition).'
