# Compares the decoded ARGB pixels of two PNGs (alpha included); prints JSON {Identical,ChangedPixels,MaxChannelDelta,DiffBox}.
param([Parameter(Mandatory)][string]$A,[Parameter(Mandatory)][string]$B)
Add-Type -AssemblyName System.Drawing
function Pixels($path){$bmp=[System.Drawing.Bitmap]::new($path);try{$r=[System.Drawing.Rectangle]::new(0,0,$bmp.Width,$bmp.Height);$d=$bmp.LockBits($r,[System.Drawing.Imaging.ImageLockMode]::ReadOnly,[System.Drawing.Imaging.PixelFormat]::Format32bppArgb);$buf=New-Object byte[] ($d.Stride*$bmp.Height);[Runtime.InteropServices.Marshal]::Copy($d.Scan0,$buf,0,$buf.Length);$bmp.UnlockBits($d);@{W=$bmp.Width;H=$bmp.Height;P=$buf}}finally{$bmp.Dispose()}}
$x=Pixels $A;$y=Pixels $B
if($x.W -ne $y.W -or $x.H -ne $y.H){'{"Identical":false,"Reason":"size"}';exit}
$code=@'
public static class PngDiffArgb{public static long[] Run(byte[] a,byte[] b,int w){long changed=0,max=0,x0=long.MaxValue,y0=long.MaxValue,x1=-1,y1=-1;for(int i=0;i<a.Length;i+=4){bool c=false;for(int k=0;k<4;k++){int d=System.Math.Abs(a[i+k]-b[i+k]);if(d>0)c=true;if(d>max)max=d;}if(c){changed++;long p=i/4,x=p%w,y=p/w;if(x<x0)x0=x;if(y<y0)y0=y;if(x>x1)x1=x;if(y>y1)y1=y;}}return new long[]{changed,max,x0,y0,x1,y1};}}
'@
if(-not ('PngDiffArgb' -as [type])){Add-Type -TypeDefinition $code}
$r=[PngDiffArgb]::Run($x.P,$y.P,$x.W)
[pscustomobject]@{A=$A;B=$B;Width=$x.W;Height=$x.H;Identical=($r[0] -eq 0);ChangedPixels=$r[0];MaxChannelDelta=$r[1];DiffBox=if($r[0] -gt 0){"$($r[2]),$($r[3])-$($r[4]),$($r[5])"}else{''}}|ConvertTo-Json -Compress
