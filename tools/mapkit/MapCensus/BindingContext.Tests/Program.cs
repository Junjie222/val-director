// Archive-free regression for the context boundary used by the production resolver.
// Numeric FPackageIndex import indices are scoped to their original package object.
var enclosing = new object();
var inheritedTemplate = new object();
var sameNamedDifferentPackageVersion = new object();
var failures = new List<string>();
void Check(bool expected, object? owner, object? context, string label)
{
    var actual = BindingContextPolicy.CanUseEnclosingImportTable(owner, context);
    if (actual != expected) failures.Add(label);
}
Check(true, enclosing, enclosing, "same reference-owner package keeps package-store path");
Check(false, inheritedTemplate, enclosing, "inherited-template index cannot use enclosing level imports");
Check(false, null, enclosing, "ownerless index cannot borrow an enclosing import table");
Check(false, enclosing, null, "missing enclosing context cannot supply an import table");
Check(false, sameNamedDifferentPackageVersion, enclosing, "another package instance is not the reference context");
Check(false, null, null, "two absent contexts do not form a valid binding context");
foreach (var label in failures) Console.Error.WriteLine("FAIL: " + label);
Console.WriteLine($"binding-context regression: {6 - failures.Count}/6 passed; no game assets read");
return failures.Count == 0 ? 0 : 1;
