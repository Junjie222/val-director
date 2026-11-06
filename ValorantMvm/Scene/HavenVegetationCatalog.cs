namespace ValorantMvm;

// Names audited from the exact native Haven GLB JSON. A node includes every material primitive;
// separately exported canopy/trunk nodes remain honestly labelled parts, never an invented whole tree.
// Existing map:<node> ids are preserved. Only one native placement per mesh variant gets a friendly entry.
static class HavenVegetationCatalog
{
 internal const string SceneSha256="3a5a2ec910ea67b40756e20693e4899868bfc3abd9352d68d6b29db33926fbb8";
 internal sealed record Entry(int Node,int Mesh,string Name);
 internal static readonly Entry[] Entries=[
  new(676,154,"Long bush"),new(689,155,"Sparse maple wall vine"),new(690,156,"Long clover shrub"),
  new(714,158,"Hanging plant B"),new(715,159,"Ground leaves A"),new(718,160,"Ground leaves B"),new(726,161,"Ground leaves C"),
  new(739,162,"Wall filler foliage"),new(790,163,"Grass patch"),new(804,164,"Potted plant A"),new(808,165,"Potted plant B"),new(811,166,"Potted plant C"),new(812,167,"Potted plant D"),
  new(842,183,"Flowering tree D"),new(1214,253,"Orange daisies"),new(1327,265,"Planter A with foliage"),new(1328,266,"Planter C with foliage"),new(1331,267,"Bush A"),new(1332,268,"Corner foliage A"),
  new(1618,350,"Beech canopy · foliage only"),new(2369,414,"Small clover shrub"),new(2370,415,"Weed clump"),new(2396,416,"Vertical weeds"),new(2437,417,"Petunia clump"),
  new(2528,421,"Bush B"),new(2535,422,"Corner foliage B"),new(2537,423,"Desert plant"),new(2657,450,"Conifer A"),new(2667,451,"Conifer B"),new(2674,452,"Conifer C"),
  new(2700,453,"Tree canopy · foliage only"),new(2713,454,"Tree trunk · part"),new(3659,516,"Hanging plant A"),new(3667,517,"Hanging plant D"),new(4821,634,"Small bush"),new(4823,635,"Small maple wall vine"),
  new(4904,636,"Horizontal weed grass"),new(4906,637,"Horizontal weed grass · pale"),new(4919,646,"Small grass A"),new(4921,647,"Small grass B"),new(4922,648,"Small grass C"),new(4924,649,"Small grass D"),
  new(5011,670,"Planter D with foliage"),new(5937,781,"Corner foliage · native wind mesh"),new(6265,822,"Ashen tree A"),new(6269,823,"Ashen tree B"),new(6270,824,"Ashen tree C"),new(7680,973,"Beech canopy · muted foliage only")
 ];
 internal static string? Name(string sceneSha256,int node,int mesh)=>sceneSha256==SceneSha256?Entries.FirstOrDefault(x=>x.Node==node&&x.Mesh==mesh)?.Name:null;
}
