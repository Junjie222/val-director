using System.Windows.Media.Media3D;
namespace ValorantMvm;

// The pictures of skins prepared on this PC (two thousand pixels a side, several for each surface), decoded away from the thread that draws. The
// first frame of a match can show ten skins at once; decoding their pictures one after another there held the view for many seconds. The drawing
// thread takes what is ready and hands it to the graphics card; what is not ready it decodes itself, by the same code, so the pictures are the same.
internal static class PreparedPictures
{
 internal readonly record struct Key(string File,string Role);
 internal readonly record struct Picture(byte[] Bgra,int Width,int Height);
 internal sealed record Job(Key Key,Func<Picture> Read);
 // Pictures waiting for the drawing thread. One takes 16 MB, so only a few wait at a time; the oldest gives way.
 internal const int Limit=12,Together=8;
 static readonly object gate=new();static readonly Dictionary<Key,Picture> ready=new();static readonly LinkedList<Key> order=new();static readonly HashSet<Key> offered=new();
 internal static int Waiting{get{lock(gate)return ready.Count;}}
 internal static Job Base(string file,int blend,float clip)=>new(new(NativeCosmeticMaterials.PictureKey(file),blend switch{0=>"base",1=>$"cut {clip:R}",_=>"blend"}),()=>
 {var (bytes,width,height)=NativeCosmeticMaterials.Pixels(file);NativeCosmeticMaterials.Cut(bytes,blend,clip);return new(bytes,width,height);});
 internal static Job Normal(string file)=>new(new(NativeCosmeticMaterials.PictureKey(file),"normal"),()=>{var (bytes,width,height)=NativeCosmeticMaterials.Pixels(file);return new(bytes,width,height);});
 internal static Job Masks(string? mrs,string? aem)=>new(new(NativeCosmeticMaterials.PictureKey(mrs)+"|"+NativeCosmeticMaterials.PictureKey(aem),"masks"),()=>{var (bytes,width,height)=NativeCosmeticMaterials.SurfaceMasks(mrs,aem);return new(bytes,width,height);});
 // What the renderer will ask for when it builds this surface; nothing for a surface that was not prepared here.
 internal static IEnumerable<Job> For(NativeCosmeticMaterials.Binding? binding)
 {
  if(binding is not {Prepared:true})yield break;
  if(binding.BaseColourFile is { } colour)yield return Base(colour,binding.BlendMode,binding.Clip);
  if(binding.NormalFile is { } normal)yield return Normal(normal);
  if(binding.MetalFile is not null||binding.Glows)yield return Masks(binding.MetalFile,binding.AemFile);
 }
 internal static IEnumerable<Job> For(Material material)=>NativeCosmeticMaterials.TryGet(material,out var binding)?For(binding):[];
 internal static void Offer(Key key,Picture picture)
 {
  lock(gate)
  {
   offered.Add(key);if(!ready.TryAdd(key,picture))return;order.AddLast(key);
   while(ready.Count>Limit){var old=order.First!.Value;order.RemoveFirst();ready.Remove(old);}
  }
 }
 // The picture, decoded now unless it was ready; it is given away, nothing keeps it here.
 internal static Picture Take(Job job)
 {
  lock(gate){offered.Add(job.Key);if(ready.Remove(job.Key,out var picture)){order.Remove(job.Key);return picture;}}
  return job.Read();
 }
 internal static void Clear(){lock(gate){ready.Clear();order.Clear();offered.Clear();}}
 static bool Failed(Exception error)=>error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or FormatException or OverflowException or System.Runtime.InteropServices.COMException or ArgumentException;
 // Several at once, for the thread that is about to need all of them. One that cannot be read is left to its own turn, which reports it.
 internal static void ReadTogether(IReadOnlyList<Job> jobs)
 {
  if(jobs.Count<2)return;
  Parallel.ForEach(jobs,new ParallelOptions{MaxDegreeOfParallelism=Math.Clamp(Environment.ProcessorCount-1,1,Together)},job=>
  {
   lock(gate)if(ready.ContainsKey(job.Key))return;
   try{Offer(job.Key,job.Read());}catch(Exception error)when(Failed(error)){}
  });
 }
 // Ahead of time on a worker thread, four at once, as far as there is room: what does not fit is decoded by the drawing thread when it gets there.
 // Stops when `busy` says the user plays or flies.
 internal static void ReadAhead(IEnumerable<Job> jobs,CancellationToken token,Func<bool> busy)
 {
  foreach(var group in jobs.DistinctBy(j=>j.Key).Where(j=>{lock(gate)return !offered.Contains(j.Key);}).Chunk(4))
  {
   for(var waited=0;Waiting+group.Length>Limit&&waited<2000&&!busy()&&!token.IsCancellationRequested;waited+=50)Thread.Sleep(50);
   if(token.IsCancellationRequested||busy()||Waiting+group.Length>Limit)return;
   Parallel.ForEach(group,job=>{try{Offer(job.Key,job.Read());}catch(Exception error)when(Failed(error)){}});
  }
 }
}
