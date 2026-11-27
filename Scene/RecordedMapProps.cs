using System.Text.Json;
using System.Windows.Media.Media3D;

namespace ValorantMvm;

// The original map pack supplies rigid local-space geometry. The recording supplies
// the original transforms and visibility, including the state when recording began.
sealed class RecordedMapProps
{
    readonly record struct Key(int Tick, Vector3D Position, Quaternion Rotation, Vector3D Scale, bool Visible);
    sealed record Track(SceneObject Object, string Mesh, Key[] Keys);

    readonly SourceTakeBinding clip;
    readonly int rate;
    readonly Track[] tracks;
    readonly Dictionary<string,string> files;
    readonly Dictionary<string,RecordedPlayers.Part[]> cache = [];

    RecordedMapProps(SourceTakeBinding clip, int rate, Track[] tracks, Dictionary<string,string> files)
    {
        this.clip = clip;
        this.rate = rate;
        this.tracks = tracks;
        this.files = files;
    }

    internal int Count => tracks.Length;
    internal string SceneSha256 => clip.SceneSha256;
    static bool Hash(string hash) => hash.Length == 64 && hash.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    static Dictionary<string,string> Resolve(MapPack map, Dictionary<string,string> identities)
    {
        var external = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "Valorant-Source","map-props",map.Codename,map.SceneSha256,"props.json");
        var layer = map.Layer("source_props");
        string manifest = layer?.Path ?? external;
        if (!File.Exists(manifest) || new FileInfo(manifest).Length > 4*1024*1024)
            throw new InvalidDataException("The recorded moving map objects need their original props.json.");
        using var stream = File.OpenRead(manifest);
        if (layer != null)
        {
            if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream)) != layer.Sha256)
                throw new InvalidDataException("The map prop manifest changed.");
            stream.Position=0;
        }
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        if (root.GetProperty("schema").GetString() != "valorant-source-map-props-1" ||
            root.GetProperty("scene").GetString() != map.SceneSha256 || root.GetProperty("codename").GetString() != map.Codename)
            throw new InvalidDataException("The moving object manifest belongs to a different map scene.");
        var props = root.GetProperty("props").EnumerateArray().ToDictionary(p => p.GetProperty("id").GetString()!, p => p.GetProperty("meshSha256").GetString());
        if (identities.Any(i => props.GetValueOrDefault(i.Key) != i.Value))
            throw new InvalidDataException("A recorded map object differs from the installed mesh identity.");
        var assets = root.GetProperty("assets").EnumerateArray().ToDictionary(p => p.GetProperty("sha256").GetString()!, p => p.GetProperty("file").GetString());
        var result = new Dictionary<string,string>();
        foreach (string hash in identities.Values.Distinct())
        {
            if (assets.GetValueOrDefault(hash) != hash+".glb")
                throw new InvalidDataException("The native map object mesh is missing from the installed set.");
            string file = Path.Combine(Path.GetDirectoryName(manifest)!,hash+".glb");
            if (!File.Exists(file) || new FileInfo(file).Length is <20 or >24*1024*1024)
                throw new InvalidDataException("The original map object mesh is missing or has an invalid size.");
            result.Add(hash,file);
        }
        return result;
    }

    static double[] Numbers(JsonElement pose, string field, int count, double bound)
    {
        var vector=pose.GetProperty(field);
        if (vector.GetArrayLength()!=count) throw new InvalidDataException("Invalid map prop transform dimensions.");
        var values=vector.EnumerateArray().Select(v=>v.GetDouble()).ToArray();
        if (values.Any(v=>!double.IsFinite(v)||Math.Abs(v)>bound)) throw new InvalidDataException("Invalid map prop transform value.");
        return values;
    }

    internal static RecordedMapProps? Read(SourceTakeBinding clip,JsonElement take,MapPack map)
    {
        if (!take.TryGetProperty("mapProps",out var rows) || rows.GetArrayLength()==0) return null;
        if (rows.GetArrayLength()>40) throw new InvalidDataException("Too many recorded map objects.");
        int frames=take.GetProperty("frames").GetArrayLength(), rate=take.GetProperty("tickRate").GetInt32();
        var identities=new Dictionary<string,string>();
        var tracks=new List<Track>();
        foreach (var row in rows.EnumerateArray())
        {
            string id=row.GetProperty("id").GetString()!, hash=row.GetProperty("meshSha256").GetString()!;
            if (id is not {Length:>0 and <=80} || !id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_') ||
                hash==null || !Hash(hash) || !identities.TryAdd(id,hash)) throw new InvalidDataException("Invalid captured map object identity.");
            var entries=row.GetProperty("keys");
            if (entries.GetArrayLength()<1 || entries.GetArrayLength()>frames) throw new InvalidDataException("Invalid map prop track length.");
            var keys=new Key[entries.GetArrayLength()];
            int i=0, previous=-1;
            foreach (var entry in entries.EnumerateArray())
            {
                int tick=entry.GetProperty("tick").GetInt32();
                if (tick<=previous || tick>=frames || i==0&&tick!=0) throw new InvalidDataException("Invalid map prop sample time.");
                var p=Numbers(entry,"p",3,10000); var q=Numbers(entry,"q",4,1.001); var s=Numbers(entry,"s",3,100);
                if (s.Any(v=>Math.Abs(v)<0.00001) || Math.Abs(Math.Sqrt(q.Sum(v=>v*v))-1)>0.001)
                    throw new InvalidDataException("Invalid captured map prop scale or rotation.");
                // GltfScene already converted local geometry from glTF metres/Y-up to Director centimetres/Z-up.
                var rotation = new Quaternion(q[0],-q[2],q[1],q[3]); rotation.Normalize();
                keys[i++]=new(tick,new(100*p[0],-100*p[2],100*p[1]),rotation,new(s[0],s[2],s[1]),entry.GetProperty("visible").GetBoolean());
                previous=tick;
            }
            tracks.Add(new(new SceneObject{Id="captured-map/"+id,Kind="prop",Name=id,Asset=hash},hash,keys));
        }
        return new(clip,rate,[..tracks],Resolve(map,identities));
    }

    internal IEnumerable<SceneObjectPose> At(long time)
    {
        double tick=Math.Clamp(clip.InSeconds+(time-clip.StartMs)/1000d,clip.InSeconds,clip.OutSeconds)*rate;
        foreach (var track in tracks)
        {
            var ks=track.Keys;
            int low=0, high=ks.Length-1;
            while(low<high){int mid=low+(high-low+1)/2;if(ks[mid].Tick<=tick)low=mid;else high=mid-1;}
            var a=ks[low]; if(!a.Visible)continue;
            var b=ks[Math.Min(low+1,ks.Length-1)];
            double f=b.Tick==a.Tick?0:Math.Clamp((tick-a.Tick)/(b.Tick-a.Tick),0,1);
            var m=Matrix3D.Identity;
            m.Scale(a.Scale+f*(b.Scale-a.Scale));
            m.Rotate(f==0?a.Rotation:Quaternion.Slerp(a.Rotation,b.Rotation,f,true));
            m.Translate(a.Position+f*(b.Position-a.Position));
            yield return new(track.Object,m);
        }
    }

    internal RecordedPlayers.Part[] Load(string hash)
    {
        if (cache.TryGetValue(hash,out var cached)) return cached;
        var glb=GltfScene.Load(files[hash],100,null,null,(hash,"The recorded map object mesh changed."));
        var models=glb.Model.Children.OfType<GeometryModel3D>().ToArray();
        if (models.Length==0 || models.Sum(m=>((MeshGeometry3D)m.Geometry).TriangleIndices.Count)>600000)
            throw new InvalidDataException("Invalid recorded map prop geometry.");
        return cache[hash]=[..models.Select(m=>NativePropCatalog.Part((MeshGeometry3D)m.Geometry,m.Material,
            m.BackMaterial!=null,glb.GpuBlendMaterials.Contains(m.Material),glb.GpuOpaqueAlphaMaterials.Contains(m.Material)))];
    }
}
