using System.Text.Json;
using CUE4Parse.UE4.Objects.Core.Math;
if(args.Length!=1||File.Exists(args[0]))return 2;
object Observe(float pitch,float yaw,float roll){var q=new FRotator(pitch,yaw,roll).Quaternion();var transform=new FTransform(q,new FVector(0,0,0),new FVector(1,1,1));var basis=new[]{new FVector(100,0,0),new FVector(0,100,0),new FVector(0,0,100)}.Select(x=>{var v=transform.TransformPosition(x);return new[]{v.X,v.Y,v.Z};}).ToArray();return new{Rotator=new[]{pitch,yaw,roll},Quat=new[]{q.X,q.Y,q.Z,q.W},BasisUECm=basis};}
File.WriteAllText(args[0],JsonSerializer.Serialize(new{Actor=Observe(90,315,45.68115234375f),Component=Observe(0,-179.99947f,0)},new JsonSerializerOptions{WriteIndented=true}));return 0;
