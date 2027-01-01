using OpenTK.Graphics.OpenGL4;
namespace ValorantMvm;
// The path tracer's own copy of the map (vertices, triangles, both hierarchies, room for players and effects) and its pictures take well over
// a gigabyte. Nothing else reads them, so they are given back some time after the last traced picture and built again when the next one starts.
// Its programs, emission masks and texture handles stay: they are small, and other parts may hold them.
sealed partial class GpuWorldRenderer
{
 internal bool TracerHeld=>traceInitialization.IsReady;
 // With the GL context current and no trace under way.
 internal void ReleaseTracer()
 {
  if(!traceInitialization.IsReady)return;
  CancelTraceChunks();DrainTraceSampleQuery();EndTracePasses();DeleteTraceScene();DeleteTraceTargets();traceInitialization.Reset();
 }
 void ReleaseBindlessHandles()
 {
  if(handles.Count==0)return;
  GL.Finish();
  foreach(var handle in handles.Values)GL.Arb.MakeTextureHandleNonResident(handle);
  handles.Clear();
 }
 void DeleteTraceTexture(int t)
 {
  if(t==0)return;
  if(handles.Remove(t,out var handle))GL.Arb.MakeTextureHandleNonResident(handle);
  GL.DeleteTexture(t);
 }
 void DeleteTraceScene()
 {
  ReleaseBindlessHandles();
  foreach(var buffer in new[]{traceNodes,traceWideNodes,traceVerts,traceTris,traceMats,traceIntersections,traceLamps,traceCells,traceLampIndex,traceMatGroups})if(buffer!=0)GL.DeleteBuffer(buffer);
  traceNodes=traceWideNodes=traceVerts=traceTris=traceMats=traceIntersections=traceLamps=traceCells=traceLampIndex=traceMatGroups=0;
  traceMatIndex=null;traceMatList=null;traceWorldMatRecords=[];TraceEmissiveMaterials=0;traceProgram=0;
 }
 void DeleteTraceTargets()
 {
  foreach(var t in new[]{out16Tex,accumTex,accumBgTex,primaryAdditiveTex,outTex,auxTex,aux2Tex,demodTex,demod2Tex,geomTex,hdrTex,sampleCountsTex,varianceTex,skyDomeBgTex,shaftMapTex})DeleteTraceTexture(t);
  if(skyDomeBgDepth!=0)GL.DeleteRenderbuffer(skyDomeBgDepth);
  if(skyDomeBgFbo!=0)GL.DeleteFramebuffer(skyDomeBgFbo);
  out16Tex=accumTex=accumBgTex=primaryAdditiveTex=outTex=auxTex=aux2Tex=demodTex=demod2Tex=geomTex=hdrTex=sampleCountsTex=varianceTex=skyDomeBgTex=skyDomeBgDepth=skyDomeBgFbo=skyDomeBgW=skyDomeBgH=shaftMapTex=shaftMapSize=0;traceW=traceH=0;
  traceTextureStorage.Clear();
 }
}
