# mapkit: batch base-colour downscale with Windows' own imaging codecs (WIC through WPF; nothing installed).
# Usage: resize_png.ps1 -List <json [{src,dst,max}]> -Report <new json>
# Each source PNG is decoded with WIC's decode-time scaler to fit max x max (aspect kept, never enlarged), converted to
# BGRA32 and written as a new PNG (BGR24 when every alpha byte is 255). Existing dst files are kept (cache).
# The report lists source/output sizes, the alpha minimum and the output SHA-256 for each item.
param([Parameter(Mandatory)][string]$List,[Parameter(Mandatory)][string]$Report)
$ErrorActionPreference='Stop'
if(Test-Path -LiteralPath $Report){throw "report exists: $Report"}
Add-Type -ReferencedAssemblies PresentationCore,WindowsBase,System.Xaml -TypeDefinition @'
using System;using System.IO;using System.Security.Cryptography;using System.Windows.Media;using System.Windows.Media.Imaging;
public static class MapkitResize{
 public static string Run(string src,string dst,int max){
  var bytes=File.ReadAllBytes(src);int w,h;
  using(var probe=new MemoryStream(bytes)){var f=BitmapDecoder.Create(probe,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];w=f.PixelWidth;h=f.PixelHeight;}
  double s=Math.Min(1.0,(double)max/Math.Max(w,h));int tw=Math.Max(1,(int)Math.Round(w*s)),th=Math.Max(1,(int)Math.Round(h*s));
  var bi=new BitmapImage();bi.BeginInit();bi.CacheOption=BitmapCacheOption.OnLoad;bi.StreamSource=new MemoryStream(bytes);if(s<1){bi.DecodePixelWidth=tw;bi.DecodePixelHeight=th;}bi.EndInit();bi.Freeze();
  var bgra=new FormatConvertedBitmap(bi,PixelFormats.Bgra32,null,0);int stride=bgra.PixelWidth*4;var px=new byte[stride*bgra.PixelHeight];bgra.CopyPixels(px,stride,0);
  int amin=255;for(int i=3;i<px.Length;i+=4)if(px[i]<amin)amin=px[i];
  BitmapSource outBmp=BitmapSource.Create(bgra.PixelWidth,bgra.PixelHeight,96,96,PixelFormats.Bgra32,null,px,stride);
  if(amin==255)outBmp=new FormatConvertedBitmap(outBmp,PixelFormats.Bgr24,null,0);
  if(!File.Exists(dst)){var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(outBmp));var tmp=dst+".partial";using(var fs=new FileStream(tmp,FileMode.Create,FileAccess.Write))enc.Save(fs);File.Move(tmp,dst);}
  string sha;using(var fs=File.OpenRead(dst))sha=BitConverter.ToString(SHA256.Create().ComputeHash(fs)).Replace("-","").ToLowerInvariant();
  return w+" "+h+" "+bgra.PixelWidth+" "+bgra.PixelHeight+" "+amin+" "+sha;
 }
}
'@
$items=Get-Content -LiteralPath $List -Raw|ConvertFrom-Json;$rows=New-Object System.Collections.Generic.List[object];$n=0
foreach($it in $items){
 $n++;try{$null=[IO.Directory]::CreateDirectory($it.dst.Substring(0,$it.dst.LastIndexOf('\')));$r=[MapkitResize]::Run($it.src,$it.dst,[int]$it.max).Split(' ')
  $rows.Add([ordered]@{src=$it.src;dst=$it.dst;max=[int]$it.max;src_w=[int]$r[0];src_h=[int]$r[1];w=[int]$r[2];h=[int]$r[3];alpha_min=[int]$r[4];sha256=$r[5]})}
 catch{$rows.Add([ordered]@{src=$it.src;dst=$it.dst;max=[int]$it.max;error=$_.Exception.GetBaseException().Message})}
 if($n%200 -eq 0){"resized $n/$($items.Count)"}
}
[IO.File]::WriteAllText($Report,(ConvertTo-Json -InputObject $rows.ToArray() -Depth 4),(New-Object Text.UTF8Encoding($false)))
"resized $n images"
