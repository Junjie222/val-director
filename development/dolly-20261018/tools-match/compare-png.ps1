# Byte-compares the decoded 32-bit pixels of two PNGs; prints JSON {Identical,ChangedPixels,MaxChannelDelta,MeanAbsDelta}.
param([Parameter(Mandatory)][string]$A,[Parameter(Mandatory)][string]$B)
Add-Type -AssemblyName System.Drawing
function Pixels($path){$bmp=[System.Drawing.Bitmap]::new($path);try{$r=[System.Drawing.Rectangle]::new(0,0,$bmp.Width,$bmp.Height);$d=$bmp.LockBits($r,[System.Drawing.Imaging.ImageLockMode]::ReadOnly,[System.Drawing.Imaging.PixelFormat]::Format32bppArgb);$buf=New-Object byte[] ($d.Stride*$bmp.Height);[Runtime.InteropServices.Marshal]::Copy($d.Scan0,$buf,0,$buf.Length);$bmp.UnlockBits($d);@{W=$bmp.Width;H=$bmp.Height;P=$buf}}finally{$bmp.Dispose()}}
$x=Pixels $A;$y=Pixels $B
if($x.W -ne $y.W -or $x.H -ne $y.H){'{"Identical":false,"Reason":"size"}';exit}
$code=@'
public static class PngDiff{public static long[] Run(byte[] a,byte[] b){long changed=0,max=0,sum=0;for(int i=0;i<a.Length;i+=4){bool c=false;for(int k=0;k<3;k++){int d=System.Math.Abs(a[i+k]-b[i+k]);if(d>0)c=true;if(d>max)max=d;sum+=d;}if(c)changed++;}return new long[]{changed,max,sum};}}
'@
if(-not ('PngDiff' -as [type])){Add-Type -TypeDefinition $code}
$r=[PngDiff]::Run($x.P,$y.P)
[pscustomobject]@{A=$A;B=$B;Width=$x.W;Height=$x.H;Identical=($r[0] -eq 0);ChangedPixels=$r[0];MaxChannelDelta=$r[1];MeanAbsDelta=[math]::Round($r[2]/($x.W*$x.H*3),6)}|ConvertTo-Json -Compress
