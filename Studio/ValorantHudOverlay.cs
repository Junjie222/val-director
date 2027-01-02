using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ValorantMvm;

// 1:1 VALORANT in-game HUD overlay for both the live Studio viewport and offline still/video exports.
// Reference layout is 1920x1080 virtual coordinates scaled by min(w/1920, h/1080) with edge/center anchoring
// so 16:9, 21:9, 4:3 and vertical frames preserve authentic proportions without collisions.
// Clean-room MIT implementation using only WPF DrawingContext and Valorant Director's own replay data layers.
public sealed class ValorantHudOverlay : FrameworkElement
{
 // ---- 1920x1080 reference constants
 const double RefWidth = 1920.0, RefHeight = 1080.0;
 const long CombatDurationMs = 100_000;
 const long KillFeedDurationMs = 5500;
 const double KillFeedInMs = 140.0, KillFeedOutMs = 500.0;
 const int KillFeedMaxRows = 5;

 // ---- Typography (Bahnschrift is pre-installed on Windows 10/11 and closely matches VALORANT's DIN-style HUD)
 static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
 static readonly FontFamily HudFont = new("Bahnschrift, Segoe UI");
 static readonly FontFamily UiFont = new("Segoe UI");
 static readonly Typeface[] Faces =
 [
  new(HudFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Condensed),       // 0: condensed bold numerals / headers
  new(HudFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Condensed),   // 1: condensed semibold labels
  new(HudFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Condensed),     // 2: condensed regular
  new(UiFont, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),       // 3: crisp UI text
  new(UiFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal)            // 4: bold UI badges
 ];

 // ---- Frozen brushes & pens (zero per-frame WPF resource allocations)
 static SolidColorBrush Solid(uint argb)
 {
  var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
  b.Freeze();
  return b;
 }
 static LinearGradientBrush Grad(uint c0, uint c1, bool horizontal = false)
 {
  static Color C(uint v) => Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
  var b = new LinearGradientBrush(C(c0), C(c1), new Point(0, 0), horizontal ? new Point(1, 0) : new Point(0, 1));
  b.Freeze();
  return b;
 }
 static Pen MakePen(Brush brush, double thickness, bool round = false)
 {
  var p = new Pen(brush, thickness);
  if (round)
  {
   p.StartLineCap = p.EndLineCap = PenLineCap.Round;
   p.LineJoin = PenLineJoin.Round;
  }
  p.Freeze();
  return p;
 }
 static StreamGeometry Poly(bool filled, bool closed, params (double X, double Y)[] pts)
 {
  var g = new StreamGeometry();
  using (var c = g.Open())
  {
   c.BeginFigure(new Point(pts[0].X, pts[0].Y), filled, closed);
   for (var i = 1; i < pts.Length; i++) c.LineTo(new Point(pts[i].X, pts[i].Y), true, false);
  }
  g.Freeze();
  return g;
 }

 // Core VALORANT HUD palette
 static readonly Brush AllyAccent = Solid(0xFF44D7B6);
 static readonly Brush AllyAccentBright = Solid(0xFF6EF0D4);
 static readonly Brush EnemyAccent = Solid(0xFFFA4454);
 static readonly Brush NeutralAccent = Solid(0xFF8CA0B0);
 static readonly Brush GoldHighlight = Solid(0xFFFFF2C8);
 static readonly Brush AmberBrush = Solid(0xFFF5C451);
 static readonly Brush WhiteBrush = Solid(0xFFF7FAFC);
 static readonly Brush PureWhite = Solid(0xFFFFFFFF);
 static readonly Brush MutedWhite = Solid(0xFFB4C3CE);
 static readonly Brush DimWhite = Solid(0xFF7B8C99);
 static readonly Brush VeryDimWhite = Solid(0x45FFFFFF);
 static readonly Brush DarkInk = Solid(0xFF0E161E);

 // Backings & gradients
 static readonly Brush TopVignette = Grad(0x5205090E, 0x0005090E);
 static readonly Brush ClockFill = Grad(0xDF131D27, 0xD40A1017);
 static readonly Brush ClockUrgentFill = Grad(0xE22E1118, 0xD81B0A0E);
 static readonly Brush AllyScoreFill = Grad(0xDC163638, 0xD40C1E23);
 static readonly Brush EnemyScoreFill = Grad(0xDC3C1821, 0xD41F0C12);
 static readonly Brush NeutralScoreFill = Grad(0xDC1D2630, 0xD410161E);
 static readonly Brush PortraitAliveBg = Grad(0xD218222C, 0xD80D141C);
 static readonly Brush PortraitDeadBg = Solid(0xC2090D12);
 static readonly Brush PortraitNameStrip = Solid(0xC8090F15);
 static readonly Brush PlateFill = Grad(0xCC121B24, 0xC40A1017);
 static readonly Brush SlotNormalFill = Grad(0xCC131D27, 0xC20B121A);
 static readonly Brush SlotEquippedFill = Grad(0xDE1D4A48, 0xD40F292B);
 static readonly Brush SlotUltReadyFill = Grad(0xD81A4542, 0xCC0D2426);
 static readonly Brush KeycapDarkFill = Solid(0xE80B121A);
 static readonly Brush TrackBg = Solid(0x66000000);
 static readonly Brush TrackTick = Solid(0x990A1017);
 static readonly Brush TacticalSlashBrush = Solid(0x36FFFFFF);
 static readonly Brush BuyPillFill = Solid(0xCC0D161F);
 static readonly Brush DeadBannerFill = Grad(0xD8131B24, 0xCE0B1017);
 static readonly Brush LoadoutActiveBg = Grad(0x1813262A, 0xA8184544, horizontal: true);
 static readonly Brush LoadoutSpikeBg = Grad(0x182A1318, 0xA84A1822, horizontal: true);
 static readonly Brush LoadoutIdleBg = Grad(0x000D141C, 0x6A0D141C, horizontal: true);

 // Killfeed split gradients
 static readonly Brush FeedAllyLeft = Grad(0xDF1B544F, 0xCF123736, horizontal: true);
 static readonly Brush FeedAllyRight = Grad(0xCF123736, 0xDF1B544F, horizontal: true);
 static readonly Brush FeedEnemyLeft = Grad(0xDF6E1E2B, 0xCF4B151F, horizontal: true);
 static readonly Brush FeedEnemyRight = Grad(0xCF4B151F, 0xDF6E1E2B, horizontal: true);
 static readonly Brush FeedNeutralLeft = Grad(0xD4242D38, 0xC8182029, horizontal: true);
 static readonly Brush FeedNeutralRight = Grad(0xC8182029, 0xD4242D38, horizontal: true);

 // Frozen pens
 static readonly Pen HairlineWhite = MakePen(Solid(0x36FFFFFF), 1.0);
 static readonly Pen HairlineMuted = MakePen(Solid(0x22FFFFFF), 1.0);
 static readonly Pen HairlineDivider = MakePen(Solid(0x2AFFFFFF), 1.0);
 static readonly Pen AllyBorderPen = MakePen(Solid(0x6644D7B6), 1.0);
 static readonly Pen AllyGlowPen = MakePen(AllyAccentBright, 1.6);
 static readonly Pen EnemyBorderPen = MakePen(Solid(0x66FA4454), 1.0);
 static readonly Pen EnemyUrgentPen = MakePen(EnemyAccent, 1.5);
 static readonly Pen NeutralBorderPen = MakePen(Solid(0x558CA0B0), 1.0);
 static readonly Pen PovBorderPen = MakePen(PureWhite, 1.8);
 static readonly Pen SelfKillPen = MakePen(GoldHighlight, 1.5);
 static readonly Pen KeycapBorderPen = MakePen(Solid(0x60FFFFFF), 1.0);
 static readonly Pen DeadCrossPen = MakePen(Solid(0xCCFA4454), 1.9, round: true);
 static readonly Pen HeadshotPen = MakePen(WhiteBrush, 1.5, round: true);
 static readonly Pen WallbangPen = MakePen(WhiteBrush, 1.5, round: true);
 static readonly Pen SpikeRingPen = MakePen(EnemyAccent, 1.6, round: true);
 static readonly Pen ShieldOutlinePen = MakePen(Solid(0x66FFFFFF), 1.4, round: true);
 static readonly Pen ShieldSolidPen = MakePen(WhiteBrush, 1.4, round: true);
 static readonly Pen IconStrokeWhite = MakePen(WhiteBrush, 1.7, round: true);
 static readonly Pen IconStrokeDim = MakePen(Solid(0x55FFFFFF), 1.5, round: true);
 static readonly Pen SeamPen = MakePen(Solid(0x2EFFFFFF), 1.0);

 // ---- Frozen geometric shapes (pre-built once in local coordinates, zero per-frame allocations)
 static readonly StreamGeometry ClockShape = Poly(true, true, (-52, 0), (52, 0), (52, 42), (44, 52), (-44, 52), (-52, 42));
 static readonly StreamGeometry AllyScoreShape = Poly(true, true, (6, 0), (58, 0), (58, 42), (52, 48), (0, 48), (0, 6));
 static readonly StreamGeometry EnemyScoreShape = Poly(true, true, (0, 0), (52, 0), (58, 6), (58, 48), (6, 48), (0, 42));
 static readonly StreamGeometry LeftWingShape = Poly(true, true, (10, 0), (212, 0), (212, 64), (202, 74), (0, 74), (0, 10));
 static readonly StreamGeometry RightWingShape = Poly(true, true, (0, 0), (202, 0), (212, 10), (212, 74), (10, 74), (0, 64));
 static readonly StreamGeometry SlotSmallShape = Poly(true, true, (6, 0), (86, 0), (86, 68), (80, 74), (0, 74), (0, 6));
 static readonly StreamGeometry SlotUltShape = Poly(true, true, (8, 0), (106, 0), (114, 8), (114, 66), (106, 74), (8, 74), (0, 66), (0, 8));
 static readonly StreamGeometry DeadBannerShape = Poly(true, true, (10, 0), (350, 0), (360, 10), (360, 44), (10, 44), (0, 34), (0, 10));
 static readonly StreamGeometry ProgressPlateShape = Poly(true, true, (8, 0), (282, 0), (290, 8), (290, 44), (8, 44), (0, 36), (0, 8));
 static readonly StreamGeometry BuyPillShape = Poly(true, true, (5, 0), (87, 0), (92, 5), (87, 17), (5, 17), (0, 12), (0, 5));
 static readonly StreamGeometry PovChevron = Poly(true, true, (-4.5, 0), (4.5, 0), (0, 5));
 static readonly StreamGeometry ShieldIcon = Poly(true, true, (0, -11), (9, -8), (9, 1), (0, 11), (-9, 1), (-9, -8));
 static readonly StreamGeometry SpikeCoreIcon = BuildSpikeCoreGeometry();
 static readonly StreamGeometry SpikeSmallBadge = Poly(true, true, (0, -5), (4.5, 0), (0, 5), (-4.5, 0));
 static readonly StreamGeometry SpikePulseDiamond = Poly(false, true, (0, -16), (14, 0), (0, 16), (-14, 0));
 static readonly StreamGeometry AtkMicroIcon = Poly(true, true, (0, -4), (4, 1), (1.5, 1), (1.5, 4), (-1.5, 4), (-1.5, 1), (-4, 1));
 static readonly StreamGeometry DefMicroIcon = Poly(true, true, (0, -4), (3.6, -2.6), (3.6, 0.8), (0, 4), (-3.6, 0.8), (-3.6, -2.6));
 static readonly StreamGeometry KnifeIcon = Poly(true, true, (-14, 5), (-6, 5), (12, -6), (14, -4), (2, 7), (-6, 7), (-10, 9), (-14, 7));
 static readonly StreamGeometry GenericGunIcon = Poly(true, true, (-18, -3), (14, -3), (18, -1), (18, 1), (4, 1), (2, 6), (-3, 6), (-2, 1), (-11, 1), (-14, 7), (-18, 7));
 static readonly StreamGeometry BulletGlyph = BuildBulletsGeometry();
 static readonly StreamGeometry PortraitSilhouette = BuildPortraitSilhouetteGeometry();
 static readonly StreamGeometry PolySlash = Poly(true, true, (0, 9), (5, 0), (8.5, 0), (3.5, 9));

 // Ability vector icons (clean-room tactical geometric emblems, centered around (0, 0) in ~24x24 box)
 enum AbilityGlyph { Smoke, Flash, Dash, Updraft, Heal, Shield, Recon, Bolt, Molly, Wall, Trap, Drone, Eye, Ghost, Orb, Wave, Blast, Blades, Beam, Crown, Halo, Phoenix, Arena, UltStar }
 static readonly Dictionary<AbilityGlyph, StreamGeometry> AbilityIcons = BuildAbilityIcons();

 // ---- Agent visual catalog (signature accent color, role, short label, ult cost, standard charges, slot glyphs)
 enum AgentRole { Duelist, Initiator, Controller, Sentinel }
 sealed record AgentVisual(string ShortName, AgentRole Role, Brush AccentBrush, Brush TileTint, int UltCost, int[] Charges, AbilityGlyph[] Glyphs, string[] SlotNames);
 static readonly AgentVisual DefaultAgentVisual = new("AGENT", AgentRole.Duelist, NeutralAccent, Grad(0x288CA0B0, 0x008CA0B0), 7, [1, 1, 1], [AbilityGlyph.Orb, AbilityGlyph.Flash, AbilityGlyph.Recon, AbilityGlyph.UltStar], ["ABILITY C", "ABILITY Q", "SIGNATURE", "ULTIMATE"]);
 static readonly Dictionary<string, AgentVisual> AgentCatalog = BuildAgentCatalog();
 static readonly Dictionary<AgentRole, StreamGeometry> RoleIcons = BuildRoleIcons();

 // ---- Static caches (bounded / weak, never leak across replays)
 sealed class RoundStarts(long[]? values) { public readonly long[]? Values = values; }
 static readonly ConcurrentDictionary<string, BitmapSource?> PortraitCache = new(StringComparer.OrdinalIgnoreCase);
 static readonly Dictionary<(string Text, int FaceIdx, int SizeTenths), (Geometry Glyphs, double Width, double Height)> TextCache = new(256);
 static readonly ConditionalWeakTable<MatchData, RoundStarts> CombatStartCache = new();
 static readonly object TextCacheGate = new();
 [ThreadStatic] static (int Slot, string Code, string Name, bool IsSpike)[]? LoadoutScratch;

 // Optional pack fail-soft cache (keyed by active ReplayPack so switching replays reloads cleanly and failures aren't retried every frame)
 static readonly object LayerGate = new();
 static ReplayPack? CachedLayerPack;
 static SpikeData? CachedSpike;
 static AbilityData? CachedAbilities;
 static RecordedWeaponState? CachedWeaponState;

 // Reusable offscreen export target (UI-thread only) so video export allocates zero LOH buffers per frame
 static int ExportW, ExportH;
 static RenderTargetBitmap? ExportBitmap;
 static byte[]? ExportBuffer;
 static string? ExportLastKey;
 static Rect ExportLastBounds;

 // ---- Instance state for live WPF viewport overlay
 ReplayFrame? currentFrame;
 MatchData? currentMatch;
 int currentWatched = -1;
 bool? currentIsPlayerView;
 SpikeData? currentSpike;
 AbilityData? currentAbilities;
 RecordedWeaponState? currentWeaponState;
 bool currentExplicitLayers;
 Func<string, ImageSource?>? currentGunOutline;
 int? currentHealthOverride;
 int? currentShieldOverride;
 bool currentIncludeKillFeed = true;
 string lastVisualKey = "";

 public ValorantHudOverlay()
 {
  IsHitTestVisible = false;
  Focusable = false;
  RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
 }

 // Updates the live viewport HUD; skips redundant redraws when the rendered HUD state is unchanged.
 public void Update(ReplayFrame? frame, MatchData? match, int watchedPlayer = -1, bool? isPlayerView = null,
  Func<string, ImageSource?>? gunOutline = null, int? healthOverride = null, int? shieldOverride = null,
  bool includeKillFeed = true)
 {
  currentFrame = frame;
  currentMatch = match;
  currentWatched = watchedPlayer;
  currentIsPlayerView = isPlayerView;
  currentExplicitLayers = false;
  currentSpike = null;
  currentAbilities = null;
  currentWeaponState = null;
  currentGunOutline = gunOutline;
  currentHealthOverride = healthOverride;
  currentShieldOverride = shieldOverride;
  currentIncludeKillFeed = includeKillFeed;

  var key = BuildStateKey(frame, match, watchedPlayer, isPlayerView, healthOverride, shieldOverride, includeKillFeed, gunOutline is not null);
  if (key == lastVisualKey) return;
  lastVisualKey = key;
  InvalidateVisual();
 }

 internal void UpdateWithLayers(ReplayFrame? frame, MatchData? match, int watchedPlayer, bool? isPlayerView,
  SpikeData? spike, AbilityData? abilities, RecordedWeaponState? weaponState,
  Func<string, ImageSource?>? gunOutline = null, int? healthOverride = null, int? shieldOverride = null,
  bool includeKillFeed = true)
 {
  currentFrame = frame;
  currentMatch = match;
  currentWatched = watchedPlayer;
  currentIsPlayerView = isPlayerView;
  currentExplicitLayers = true;
  currentSpike = spike;
  currentAbilities = abilities;
  currentWeaponState = weaponState;
  currentGunOutline = gunOutline;
  currentHealthOverride = healthOverride;
  currentShieldOverride = shieldOverride;
  currentIncludeKillFeed = includeKillFeed;

  lastVisualKey = "";
  InvalidateVisual();
 }

 public void Clear()
 {
  if (currentFrame is null && currentMatch is null) return;
  currentFrame = null;
  currentMatch = null;
  lastVisualKey = "";
  InvalidateVisual();
 }

 protected override void OnRenderSizeChanged(SizeChangedInfo info)
 {
  base.OnRenderSizeChanged(info);
  InvalidateVisual();
 }

 protected override void OnRender(DrawingContext dc)
 {
  if (currentFrame is null || currentMatch is null || ActualWidth < 8 || ActualHeight < 8) return;
  if (currentExplicitLayers)
  {
   DrawToWithLayers(dc, ActualWidth, ActualHeight, currentFrame, currentMatch, currentWatched, currentIsPlayerView,
    currentSpike, currentAbilities, currentWeaponState, currentGunOutline, currentHealthOverride, currentShieldOverride, currentIncludeKillFeed);
  }
  else
  {
   DrawTo(dc, ActualWidth, ActualHeight, currentFrame, currentMatch, currentWatched, currentIsPlayerView,
    currentGunOutline, currentHealthOverride, currentShieldOverride, currentIncludeKillFeed);
  }
 }

 // ---- Public static drawing & export compositing API

 public static void DrawTo(DrawingContext dc, double width, double height, ReplayFrame frame, MatchData match,
  int watchedPlayer = -1, bool? isPlayerView = null, Func<string, ImageSource?>? gunOutline = null,
  int? healthOverride = null, int? shieldOverride = null, bool includeKillFeed = true)
 {
  var (spike, abilities, weaponState) = ResolveActiveLayers();
  DrawToWithLayers(dc, width, height, frame, match, watchedPlayer, isPlayerView,
   spike, abilities, weaponState, gunOutline, healthOverride, shieldOverride, includeKillFeed);
 }

 internal static void DrawToWithLayers(DrawingContext dc, double width, double height, ReplayFrame frame, MatchData match,
  int watchedPlayer, bool? isPlayerView, SpikeData? spike, AbilityData? abilities, RecordedWeaponState? weaponState,
  Func<string, ImageSource?>? gunOutline = null, int? healthOverride = null, int? shieldOverride = null,
  bool includeKillFeed = true)
 {
  if (dc is null || frame is null || match is null) return;
  if (!double.IsFinite(width) || !double.IsFinite(height) || width < 8 || height < 8) return;

  var scale = Math.Min(width / RefWidth, height / RefHeight);
  if (!(scale > 0) || !double.IsFinite(scale)) return;

  var vw = width / scale;
  var vh = height / scale;
  var cx = vw * 0.5;
  var timeMs = frame.TimeMs;

  // Resolve watched player and POV mode
  var playerCount = match.Players.Count;
  var resolvedPlayer = watchedPlayer;
  if (resolvedPlayer < 0 || resolvedPlayer >= playerCount)
   resolvedPlayer = frame.Player >= 0 && frame.Player < playerCount ? frame.Player : match.RecordingPlayer;
  if (resolvedPlayer < 0 || resolvedPlayer >= playerCount) resolvedPlayer = -1;

  var povMode = isPlayerView ?? (frame.Pov != PovKind.None || frame.ActorView is not null);
  var allyTeam = ResolveAllyTeam(match, resolvedPlayer);
  var enemyTeam = allyTeam == 'A' ? 'B' : allyTeam == 'B' ? 'A' : '?';

  dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, 0, 0));
  try
  {
   // 1. Top-Center Match Bar (always shown)
   DrawTopMatchBar(dc, cx, match, timeMs, resolvedPlayer, povMode, allyTeam, enemyTeam, spike);

   // 2. Top-Right Killfeed (shown unless caller suppresses it to avoid duplicating CineTitles.KillFeed)
   if (includeKillFeed)
    DrawKillFeed(dc, vw, match, timeMs, resolvedPlayer, allyTeam, gunOutline);

   // 3. Bottom HUD (Player View / POV only; Free Camera stays clean)
   if (povMode)
   {
    if (frame.ActorView is { } actorView && (resolvedPlayer < 0 || !match.IsAlive(resolvedPlayer, timeMs)))
    {
     DrawSandboxActorBottomHud(dc, cx, vw, vh, actorView, timeMs, gunOutline, healthOverride, shieldOverride);
    }
    else if (resolvedPlayer >= 0)
    {
     var alive = match.IsAlive(resolvedPlayer, timeMs);
     if (alive)
     {
      DrawLiveBottomHud(dc, cx, vw, vh, frame, match, resolvedPlayer, timeMs, spike, abilities, weaponState, gunOutline, healthOverride, shieldOverride);
     }
     else
     {
      DrawDeadSpectatorBanner(dc, cx, vh, match, resolvedPlayer, timeMs, allyTeam);
     }
    }
   }
  }
  finally
  {
   dc.Pop();
  }
 }

 // Renders the HUD onto a standalone transparent Pbgra32 buffer (size = width * height * 4) for exports/tests. Must run on STA/UI thread.
 public static byte[] RenderPbgra(int width, int height, ReplayFrame frame, MatchData match,
  int watchedPlayer = -1, bool? isPlayerView = null, Func<string, ImageSource?>? gunOutline = null,
  int? healthOverride = null, int? shieldOverride = null, bool includeKillFeed = true)
 {
  if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width), "Frame size must be positive.");
  var visual = new DrawingVisual();
  RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
  using (var dc = visual.RenderOpen())
   DrawTo(dc, width, height, frame, match, watchedPlayer, isPlayerView, gunOutline, healthOverride, shieldOverride, includeKillFeed);
  var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
  bitmap.Render(visual);
  var pixels = new byte[checked(width * height * 4)];
  bitmap.CopyPixels(pixels, width * 4, 0);
  return pixels;
 }

 // Alpha-blends the HUD directly onto an 8-bit top-down BGRA export frame (reuses offscreen scratch buffer across frames). Must run on UI thread.
 public static void BlendOnto(byte[] bgraTopDown, int width, int height, ReplayFrame frame, MatchData match,
  int watchedPlayer = -1, bool? isPlayerView = null, Func<string, ImageSource?>? gunOutline = null,
  int? healthOverride = null, int? shieldOverride = null, bool includeKillFeed = true)
 {
  ArgumentNullException.ThrowIfNull(bgraTopDown);
  if (width < 8 || height < 8 || bgraTopDown.Length < (long)width * height * 4) return;
  var (pbgra, bounds) = RenderToCachedBuffer(width, height, frame, match, watchedPlayer, isPlayerView, gunOutline, healthOverride, shieldOverride, includeKillFeed);
  if (pbgra is null || bounds.IsEmpty) return;

  var x0 = Math.Max(0, (int)Math.Floor(bounds.Left) - 2);
  var y0 = Math.Max(0, (int)Math.Floor(bounds.Top) - 2);
  var x1 = Math.Min(width, (int)Math.Ceiling(bounds.Right) + 2);
  var y1 = Math.Min(height, (int)Math.Ceiling(bounds.Bottom) + 2);
  for (var y = y0; y < y1; y++)
  {
   var row = y * width * 4;
   for (var x = x0; x < x1; x++)
   {
    var i = row + x * 4;
    int a = pbgra[i + 3];
    if (a == 0) continue;
    bgraTopDown[i] = CrosshairRaster.Over(pbgra[i], bgraTopDown[i], a);
    bgraTopDown[i + 1] = CrosshairRaster.Over(pbgra[i + 1], bgraTopDown[i + 1], a);
    bgraTopDown[i + 2] = CrosshairRaster.Over(pbgra[i + 2], bgraTopDown[i + 2], a);
    bgraTopDown[i + 3] = CrosshairRaster.Over(a, bgraTopDown[i + 3], a);
   }
  }
 }

 // Alpha-blends the HUD onto a 16-bit PNG / ProRes / OpenEXR DeepFrame. Must run on UI thread.
 internal static void BlendOnto(DeepFrame deep, ReplayFrame frame, MatchData match,
  int watchedPlayer = -1, bool? isPlayerView = null, Func<string, ImageSource?>? gunOutline = null,
  int? healthOverride = null, int? shieldOverride = null, bool includeKillFeed = true)
 {
  ArgumentNullException.ThrowIfNull(deep);
  if (deep.Width < 8 || deep.Height < 8) return;
  var (pbgra, bounds) = RenderToCachedBuffer(deep.Width, deep.Height, frame, match, watchedPlayer, isPlayerView, gunOutline, healthOverride, shieldOverride, includeKillFeed);
  if (pbgra is null || bounds.IsEmpty) return;
  DeepOverlays.Blend(deep, pbgra, 0, 0, deep.Width, deep.Height);
 }

 static (byte[]? Buffer, Rect Bounds) RenderToCachedBuffer(int width, int height, ReplayFrame frame, MatchData match,
  int watchedPlayer, bool? isPlayerView, Func<string, ImageSource?>? gunOutline, int? healthOverride, int? shieldOverride,
  bool includeKillFeed)
 {
  var key = width + "x" + height + "|" + BuildStateKey(frame, match, watchedPlayer, isPlayerView, healthOverride, shieldOverride, includeKillFeed, gunOutline is not null);
  if (ExportBuffer is not null && ExportW == width && ExportH == height && key == ExportLastKey)
   return (ExportBuffer, ExportLastBounds);

  var visual = new DrawingVisual();
  RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
  using (var dc = visual.RenderOpen())
   DrawTo(dc, width, height, frame, match, watchedPlayer, isPlayerView, gunOutline, healthOverride, shieldOverride, includeKillFeed);

  var bounds = Rect.Intersect(visual.ContentBounds, new Rect(0, 0, width, height));
  if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1)
  {
   ExportLastKey = key;
   ExportLastBounds = Rect.Empty;
   return (null, Rect.Empty);
  }

  if (ExportBitmap is null || ExportW != width || ExportH != height)
  {
   ExportW = width;
   ExportH = height;
   ExportBitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
   ExportBuffer = new byte[checked(width * height * 4)];
  }
  else
  {
   ExportBitmap.Clear();
  }

  ExportBitmap.Render(visual);
  ExportBitmap.CopyPixels(ExportBuffer!, width * 4, 0);
  ExportLastKey = key;
  ExportLastBounds = bounds;
  return (ExportBuffer, bounds);
 }

 // ---- 1. Top-Center Match Bar

 static void DrawTopMatchBar(DrawingContext dc, double cx, MatchData match, long timeMs, int watchedPlayer,
  bool povMode, char allyTeam, char enemyTeam, SpikeData? spike)
 {
  // Subtle top backdrop fade for legibility over bright skies
  dc.DrawRectangle(TopVignette, null, new Rect(cx - 430, 0, 860, 78));

  var round = match.RoundAt(timeMs);
  var planted = spike?.PlantedAt(timeMs);
  var spikeActive = planted is not null && (planted.DefusedMs is null || timeMs < planted.DefusedMs.Value);

  // Center clock / spike module (104 x 52 at y = 8)
  var clockTop = 8.0;
  var clockState = ComputeClockState(match, round, timeMs, planted, spikeActive);
  var clockUrgent = spikeActive || clockState.Urgent;

  dc.PushTransform(new TranslateTransform(cx, clockTop));
  dc.DrawGeometry(clockUrgent ? ClockUrgentFill : ClockFill, clockUrgent ? EnemyUrgentPen : HairlineWhite, ClockShape);
  dc.DrawRectangle(clockUrgent ? EnemyAccent : PureWhite, null, new Rect(-15, 0, 30, 2));
  dc.Pop();

  if (spikeActive && planted is not null)
  {
   DrawSpikeClockEmblem(dc, cx, clockTop + 26, timeMs - planted.StartMs);
   var siteTag = string.IsNullOrWhiteSpace(planted.Plant.Site) ? "SPIKE PLANTED" : $"SPIKE · SITE {planted.Plant.Site.ToUpperInvariant()}";
   DrawTopSubPill(dc, cx, clockTop + 55, siteTag, EnemyAccent, EnemyBorderPen);
  }
  else
  {
   var timerBrush = clockState.Urgent ? EnemyAccent : clockState.RoundEnd ? MutedWhite : WhiteBrush;
   var timerSize = clockState.ShowTenths ? 23.5 : 26.5;
   DrawCenteredText(dc, clockState.Text, 0, timerSize, timerBrush, cx, clockTop + 26.5);
   if (clockState.BuyPhase)
   {
    DrawTopSubPill(dc, cx, clockTop + 55, "BUY PHASE", AllyAccentBright, AllyBorderPen);
   }
  }

  // Score blocks (58 x 48, flanking the center clock)
  var score = match.ScoreAt(timeMs);
  string leftScoreText, rightScoreText;
  if (score is { } s && match.TeamsKnown)
  {
   var (leftVal, rightVal) = allyTeam == 'B' ? (s.B, s.A) : (s.A, s.B);
   leftScoreText = leftVal.ToString(Inv);
   rightScoreText = rightVal.ToString(Inv);
  }
  else
  {
   leftScoreText = "—";
   rightScoreText = "—";
  }

  var leftScoreX = cx - 52 - 4 - 58;
  var rightScoreX = cx + 52 + 4;
  var scoreY = 10.0;
  var teamsKnown = match.TeamsKnown;
  var attackers = round is not null && MatchTeams.Known(round.Attackers) ? round.Attackers : '?';

  DrawScoreBlock(dc, leftScoreX, scoreY, leftScoreText, teamsKnown ? AllyScoreFill : NeutralScoreFill,
   teamsKnown ? AllyAccent : NeutralAccent, teamsKnown ? AllyBorderPen : NeutralBorderPen,
   attackers != '?' ? attackers == allyTeam : null, isLeft: true);

  DrawScoreBlock(dc, rightScoreX, scoreY, rightScoreText, teamsKnown ? EnemyScoreFill : NeutralScoreFill,
   teamsKnown ? EnemyAccent : NeutralAccent, teamsKnown ? EnemyBorderPen : NeutralBorderPen,
   attackers != '?' ? attackers == enemyTeam : null, isLeft: false);

  // Agent portrait strips (5 on left, 5 on right, expanding outward from score blocks)
  var (leftPlayers, rightPlayers) = SplitTeams(match, allyTeam, enemyTeam);
  const double tileSize = 46.0, tileGap = 4.0, scoreGap = 7.0, tileY = 11.0;

  for (var i = 0; i < leftPlayers.Count && i < 5; i++)
  {
   // Anchor flush against left score box (index 0 closest to outer left, last closest to score box)
   var fromRight = leftPlayers.Count - 1 - i;
   var x = leftScoreX - scoreGap - tileSize - fromRight * (tileSize + tileGap);
   DrawPortraitTile(dc, x, tileY, tileSize, match, leftPlayers[i], timeMs,
    isAlly: teamsKnown, isWatched: povMode && leftPlayers[i] == watchedPlayer,
    carriesSpike: spike?.Carries(leftPlayers[i], timeMs) == true,
    ultReady: teamsKnown && IsUltReady(match, leftPlayers[i], timeMs));
  }

  for (var i = 0; i < rightPlayers.Count && i < 5; i++)
  {
   var x = rightScoreX + 58 + scoreGap + i * (tileSize + tileGap);
   DrawPortraitTile(dc, x, tileY, tileSize, match, rightPlayers[i], timeMs,
    isAlly: false, isWatched: povMode && rightPlayers[i] == watchedPlayer,
    carriesSpike: !povMode && spike?.Carries(rightPlayers[i], timeMs) == true,
    ultReady: false);
  }
 }

 static void DrawScoreBlock(DrawingContext dc, double x, double y, string text, Brush fill, Brush accent, Pen border, bool? isAttacking, bool isLeft)
 {
  dc.PushTransform(new TranslateTransform(x, y));
  dc.DrawGeometry(fill, border, isLeft ? AllyScoreShape : EnemyScoreShape);
  dc.DrawRectangle(accent, null, new Rect(isLeft ? 0 : 6, 45, 52, 3));
  if (isAttacking is { } atk)
  {
   dc.PushTransform(new TranslateTransform(isLeft ? 10 : 48, 10));
   dc.PushOpacity(0.75);
   dc.DrawGeometry(accent, null, atk ? AtkMicroIcon : DefMicroIcon);
   dc.Pop();
   dc.Pop();
  }
  dc.Pop();
  DrawCenteredText(dc, text, 0, 29.0, PureWhite, x + 29, y + 23.5);
 }

 static void DrawTopSubPill(DrawingContext dc, double cx, double y, string text, Brush textBrush, Pen borderPen)
 {
  dc.PushTransform(new TranslateTransform(cx - 46, y));
  dc.DrawGeometry(BuyPillFill, borderPen, BuyPillShape);
  dc.Pop();
  DrawCenteredText(dc, text, 0, 9.5, textBrush, cx, y + 8.5);
 }

 static void DrawSpikeClockEmblem(DrawingContext dc, double cx, double cy, long elapsedMs)
 {
  var sec = Math.Max(0, elapsedMs / 1000.0);
  // Real VALORANT spike pulse accelerates across the 45-second fuse
  var freq = sec < 25 ? 1.0 : sec < 35 ? 2.0 : sec < 40 ? 4.0 : 8.0;
  var phase = (sec * freq) % 1.0;
  var ringScale = 0.65 + phase * 0.72;
  var ringOpacity = Math.Clamp((1.0 - phase) * 0.85, 0.0, 0.85);
  var corePulse = 0.78 + 0.22 * Math.Sin(phase * Math.PI * 2.0);

  if (ringOpacity > 0.02)
  {
   dc.PushOpacity(ringOpacity);
   dc.PushTransform(new MatrixTransform(ringScale, 0, 0, ringScale, cx, cy));
   dc.DrawGeometry(null, SpikeRingPen, SpikePulseDiamond);
   dc.Pop();
   dc.Pop();
  }

  dc.PushOpacity(corePulse);
  dc.PushTransform(new TranslateTransform(cx, cy));
  dc.DrawGeometry(EnemyAccent, null, SpikeCoreIcon);
  dc.DrawRectangle(PureWhite, null, new Rect(-2.5, -2.5, 5, 5));
  dc.Pop();
  dc.Pop();
 }

 static void DrawPortraitTile(DrawingContext dc, double x, double y, double size, MatchData match, int playerIndex,
  long timeMs, bool isAlly, bool isWatched, bool carriesSpike, bool ultReady)
 {
  var p = match.Players[playerIndex];
  var alive = match.IsAlive(playerIndex, timeMs);
  var vis = GetAgentVisual(p.AgentCodename, p.AgentName);
  var teamAccent = match.TeamsKnown ? (isAlly ? AllyAccent : EnemyAccent) : NeutralAccent;
  var rect = new Rect(x, y, size, size);

  // Tile backing
  dc.DrawRectangle(alive ? PortraitAliveBg : PortraitDeadBg, null, rect);

  var portrait = TryLoadAgentPortrait(p.AgentCodename, p.AgentName);
  dc.PushOpacity(alive ? 1.0 : 0.28);
  if (portrait is not null)
  {
   dc.DrawImage(portrait, new Rect(x + 1, y + 1, size - 2, size - 2));
  }
  else
  {
   // Crisp stylized tactical agent card (agent color sheen + geometric silhouette + role emblem)
   dc.DrawRectangle(vis.TileTint, null, new Rect(x + 1, y + 1, size - 2, size - 2));
   dc.PushTransform(new TranslateTransform(x + size * 0.5, y + size * 0.44));
   dc.PushOpacity(0.88);
   dc.DrawGeometry(vis.AccentBrush, null, PortraitSilhouette);
   dc.Pop();
   if (RoleIcons.TryGetValue(vis.Role, out var roleIcon))
   {
    dc.PushTransform(new TranslateTransform(-13.5, -13.5));
    dc.PushOpacity(0.75);
    dc.DrawGeometry(WhiteBrush, null, roleIcon);
    dc.Pop();
    dc.Pop();
   }
   dc.Pop();
  }
  dc.Pop();

  // Bottom micro nameplate inside tile
  dc.DrawRectangle(PortraitNameStrip, null, new Rect(x + 1, y + size - 15, size - 2, 12));
  DrawCenteredText(dc, vis.ShortName, 0, vis.ShortName.Length > 6 ? 7.2 : 8.2, alive ? WhiteBrush : DimWhite, x + size * 0.5, y + size - 9.0);

  if (alive)
  {
   // Team accent strip at bottom
   dc.DrawRectangle(teamAccent, null, new Rect(x, y + size - 3, size, 3));

   // Subtle ult-ready mint sheen along top edge for allies
   if (ultReady)
   {
    dc.DrawRectangle(AllyAccentBright, null, new Rect(x + 1, y, size - 2, 2));
   }

   // Spike carrier diamond badge
   if (carriesSpike)
   {
    dc.PushTransform(new TranslateTransform(x + size - 7.5, y + 7.5));
    dc.DrawGeometry(EnemyAccent, HairlineWhite, SpikeSmallBadge);
    dc.Pop();
   }

   // Outer frame + active POV player highlight
   if (isWatched)
   {
    dc.DrawRectangle(null, PovBorderPen, rect);
    dc.DrawRectangle(PureWhite, null, new Rect(x, y, size, 2.5));
    dc.PushTransform(new TranslateTransform(x + size * 0.5, y - 7));
    dc.DrawGeometry(PureWhite, null, PovChevron);
    dc.Pop();
   }
   else
   {
    dc.DrawRectangle(null, HairlineWhite, rect);
   }
  }
  else
  {
   // Eliminated: subtle dark border + crisp VALORANT red X / diagonal elimination mark
   dc.DrawRectangle(null, HairlineMuted, rect);
   var m = 13.0;
   dc.DrawLine(DeadCrossPen, new Point(x + m, y + m - 2), new Point(x + size - m, y + size - m - 4));
   dc.DrawLine(DeadCrossPen, new Point(x + size - m, y + m - 2), new Point(x + m, y + size - m - 4));
  }
 }

 // ---- 2. Top-Right Killfeed (1:1 VALORANT two-tone split pills)

 static void DrawKillFeed(DrawingContext dc, double vw, MatchData match, long timeMs, int watchedPlayer,
  char allyTeam, Func<string, ImageSource?>? gunOutline)
 {
  var deaths = match.Deaths;
  if (deaths.Count == 0) return;

  // Binary search upper bound for kills with TimeMs <= timeMs
  int lo = 0, hi = deaths.Count;
  while (lo < hi)
  {
   var mid = (lo + hi) >> 1;
   if (deaths[mid].TimeMs <= timeMs) lo = mid + 1;
   else hi = mid;
  }

  // Gather up to KillFeedMaxRows recent kills within [timeMs - KillFeedDurationMs, timeMs]
  var startIdx = lo;
  var minTime = timeMs - KillFeedDurationMs;
  while (startIdx > 0 && deaths[startIdx - 1].TimeMs >= minTime && lo - startIdx < KillFeedMaxRows)
   startIdx--;
  if (startIdx >= lo) return;

  const double rightMargin = 22.0, topStart = 84.0, rowH = 32.0, rowGap = 6.0;
  var y = topStart;

  for (var i = startIdx; i < lo; i++)
  {
   var k = deaths[i];
   var age = timeMs - k.TimeMs;
   if (age < 0 || age > KillFeedDurationMs) continue;

   var remaining = KillFeedDurationMs - age;
   var inT = Math.Clamp((age + 16.0) / KillFeedInMs, 0.0, 1.0);
   var outT = Math.Clamp(remaining / KillFeedOutMs, 0.0, 1.0);
   var alpha = Math.Min(inT, outT);
   if (alpha <= 0.01) continue;

   var easeIn = 1.0 - (1.0 - inT) * (1.0 - inT);
   var slideX = (1.0 - easeIn) * 26.0;

   var hasKiller = k.Killer >= 0 && k.Killer < match.Players.Count && k.Killer != k.Victim;
   var hasVictim = k.Victim >= 0 && k.Victim < match.Players.Count;
   if (!hasVictim) continue;

   var victim = match.Players[k.Victim];
   var killer = hasKiller ? match.Players[k.Killer] : null;
   var killerName = killer is not null ? CleanAgentName(killer) : "";
   var victimName = CleanAgentName(victim);

   var (weaponCode, weaponLabel) = ResolveKillWeapon(k.Weapon);
   var silhouette = weaponCode is not null ? gunOutline?.Invoke(weaponCode) : null;

   (Geometry Glyphs, double Width, double Height)? killerText = hasKiller ? MeasureText(killerName, 1, 14.5) : null;
   var victimText = MeasureText(victimName, 1, 14.5);
   (Geometry Glyphs, double Width, double Height)? weaponText = silhouette is null ? MeasureText(weaponLabel, 0, 11.5) : null;

   var weaponW = silhouette is not null && silhouette.Height > 0
    ? Math.Min(72.0, 18.0 * silhouette.Width / silhouette.Height)
    : (weaponText?.Width ?? 0.0) + 6.0;
   var weaponH = silhouette is not null && silhouette.Width > 0
    ? weaponW * silhouette.Height / silhouette.Width
    : 0.0;

   const double badgeS = 22.0, padOuter = 10.0, padInner = 10.0;
   var marksW = (k.Wallbang ? 20.0 : 0.0) + (k.Headshot ? 20.0 : 0.0);
   var leftHalfW = padOuter + (killerText is { } ktLen ? badgeS + 7.0 + ktLen.Width + padInner : 6.0);
   var midW = weaponW + marksW + 14.0;
   var rightHalfW = padInner + victimText.Width + 7.0 + badgeS + padOuter;
   var totalW = leftHalfW + midW + rightHalfW;

   var rx = vw - rightMargin - totalW + slideX;
   var splitX = rx + leftHalfW + midW * 0.5;
   var midY = y + rowH * 0.5;

   var killerIsAlly = killer is not null && match.TeamsKnown && killer.Team == allyTeam;
   var victimIsAlly = match.TeamsKnown && victim.Team == allyTeam;
   var leftBg = !hasKiller || !match.TeamsKnown ? FeedNeutralLeft : killerIsAlly ? FeedAllyLeft : FeedEnemyLeft;
   var rightBg = !match.TeamsKnown ? FeedNeutralRight : victimIsAlly ? FeedAllyRight : FeedEnemyRight;
   var leftCap = !hasKiller || !match.TeamsKnown ? NeutralAccent : killerIsAlly ? AllyAccent : EnemyAccent;
   var rightCap = !match.TeamsKnown ? NeutralAccent : victimIsAlly ? AllyAccent : EnemyAccent;
   var selfInvolved = watchedPlayer >= 0 && (k.Killer == watchedPlayer || k.Victim == watchedPlayer);

   dc.PushOpacity(alpha);
   try
   {
    // Two-tone VALORANT split backing
    dc.DrawRectangle(leftBg, null, new Rect(rx, y, splitX - rx, rowH));
    dc.DrawRectangle(rightBg, null, new Rect(splitX, y, rx + totalW - splitX, rowH));
    dc.DrawLine(SeamPen, new Point(splitX + 4, y), new Point(splitX - 4, y + rowH));

    // Team accent caps on outer edges
    dc.DrawRectangle(leftCap, null, new Rect(rx, y, 3, rowH));
    dc.DrawRectangle(rightCap, null, new Rect(rx + totalW - 3, y, 3, rowH));

    // Crisp gold-white border when POV/selected player is involved
    dc.DrawRectangle(null, selfInvolved ? SelfKillPen : HairlineMuted, new Rect(rx, y, totalW, rowH));

    var curX = rx + padOuter;

    // Killer mini-badge + name
    if (killer is not null && killerText is { } kt)
    {
     DrawMiniAgentBadge(dc, curX, midY - badgeS * 0.5, badgeS, killer);
     curX += badgeS + 7.0;
     DrawTextLeft(dc, kt, WhiteBrush, curX, midY - kt.Height * 0.5);
     curX += kt.Width + padInner;
    }
    else
    {
     curX += 6.0;
    }

    // Weapon silhouette or crisp uppercase label
    curX += 7.0;
    if (silhouette is not null)
    {
     dc.DrawImage(silhouette, new Rect(curX, midY - weaponH * 0.5, weaponW, weaponH));
    }
    else if (weaponText is { } wt)
    {
     DrawTextLeft(dc, wt, MutedWhite, curX + 3.0, midY - wt.Height * 0.5);
    }
    curX += weaponW;

    // Wallbang glyph
    if (k.Wallbang)
    {
     var wx = curX + 4.0;
     dc.DrawLine(WallbangPen, new Point(wx + 6.5, midY - 6.5), new Point(wx + 6.5, midY + 6.5));
     dc.DrawLine(WallbangPen, new Point(wx, midY), new Point(wx + 13, midY));
     dc.DrawLine(WallbangPen, new Point(wx + 9.5, midY - 3.2), new Point(wx + 13, midY));
     dc.DrawLine(WallbangPen, new Point(wx + 9.5, midY + 3.2), new Point(wx + 13, midY));
     curX += 20.0;
    }

    // Headshot reticle glyph
    if (k.Headshot)
    {
     var hcx = curX + 10.0;
     dc.DrawEllipse(null, HeadshotPen, new Point(hcx, midY), 5.2, 5.2);
     dc.DrawEllipse(WhiteBrush, null, new Point(hcx, midY), 1.8, 1.8);
     dc.DrawLine(HeadshotPen, new Point(hcx - 8.2, midY), new Point(hcx - 5.2, midY));
     dc.DrawLine(HeadshotPen, new Point(hcx + 5.2, midY), new Point(hcx + 8.2, midY));
     dc.DrawLine(HeadshotPen, new Point(hcx, midY - 8.2), new Point(hcx, midY - 5.2));
     dc.DrawLine(HeadshotPen, new Point(hcx, midY + 5.2), new Point(hcx, midY + 8.2));
    }

    // Victim name + mini-badge
    var victimX = rx + totalW - padOuter - badgeS - 7.0 - victimText.Width;
    DrawTextLeft(dc, victimText, WhiteBrush, victimX, midY - victimText.Height * 0.5);
    DrawMiniAgentBadge(dc, rx + totalW - padOuter - badgeS, midY - badgeS * 0.5, badgeS, victim);
   }
   finally
   {
    dc.Pop();
   }

   var stay = Math.Clamp(remaining / (KillFeedOutMs * 0.65), 0.0, 1.0);
   y += (rowH + rowGap) * (stay * stay * (3.0 - 2.0 * stay));
  }
 }

 static void DrawMiniAgentBadge(DrawingContext dc, double x, double y, double size, MatchPlayer p)
 {
  var rect = new Rect(x, y, size, size);
  var portrait = TryLoadAgentPortrait(p.AgentCodename, p.AgentName);
  if (portrait is not null)
  {
   dc.DrawImage(portrait, rect);
   dc.DrawRectangle(null, HairlineMuted, rect);
   return;
  }

  var vis = GetAgentVisual(p.AgentCodename, p.AgentName);
  dc.DrawRectangle(PortraitAliveBg, HairlineMuted, rect);
  dc.DrawRectangle(vis.TileTint, null, rect);
  var mono = vis.ShortName.Length >= 2 ? vis.ShortName[..2] : vis.ShortName;
  DrawCenteredText(dc, mono, 0, 9.5, vis.AccentBrush, x + size * 0.5, y + size * 0.5);
 }

 // ---- 3. Bottom HUD (Live POV)

 static void DrawLiveBottomHud(DrawingContext dc, double cx, double vw, double vh, ReplayFrame frame, MatchData match,
  int playerIndex, long timeMs, SpikeData? spike, AbilityData? abilities, RecordedWeaponState? weaponState,
  Func<string, ImageSource?>? gunOutline, int? healthOverride, int? shieldOverride)
 {
  var p = match.Players[playerIndex];
  var vis = GetAgentVisual(p.AgentCodename, p.AgentName);
  var bottomTop = vh - 96.0;

  // Resolve real recorded weapon & ability state
  var weaponSample = SafeWeaponAt(weaponState, playerIndex, timeMs);
  var equippedAbility = abilities?.EquippedAt(playerIndex, timeMs);
  var equippedSlot = ResolveEquippedAbilitySlot(p.AgentCodename, equippedAbility?.ClassName, weaponSample?.ClassPath, match.EquipmentAt(playerIndex, timeMs));

  // 3A. Bottom-Left Wing: Health & Shield
  var hp = Math.Clamp(healthOverride ?? 100, 0, 150);
  DrawHealthWing(dc, cx - 446.0, bottomTop, hp, shieldOverride);

  // 3B. Bottom-Center Wing: 4 Ability Slots (C / Q / E / X)
  var round = match.RoundAt(timeMs);
  DrawAbilityBar(dc, cx, bottomTop, match, playerIndex, vis, round, timeMs, abilities, equippedSlot);

  // 3C. Bottom-Right Wing: Active Weapon & Ammo
  DrawAmmoWing(dc, cx + 234.0, bottomTop, frame, match, playerIndex, timeMs, vis, weaponSample, equippedAbility, equippedSlot, spike, gunOutline);

  // 3D. Far Bottom-Right Vertical Loadout Rail (1 Primary / 2 Sidearm / 3 Melee / 4 Spike)
  DrawLoadoutRail(dc, vw, vh, frame, match, playerIndex, round, timeMs, weaponState, weaponSample, equippedSlot, spike, gunOutline);

  // 3E. Centered Spike Plant / Defuse Progress Bar (when POV player is actively planting or defusing)
  DrawSpikeActionBar(dc, cx, vh - 168.0, playerIndex, timeMs, spike);
 }

 static void DrawHealthWing(DrawingContext dc, double x, double y, int hp, int? shield)
 {
  var lowHp = hp <= 25;
  var overheal = hp > 100;

  // Tactical diagonal /// slashes on outer left
  DrawTacticalSlashes(dc, x - 18, y + 18, count: 3);

  // Chamfered plate
  dc.PushTransform(new TranslateTransform(x, y));
  dc.DrawGeometry(lowHp ? ClockUrgentFill : PlateFill, lowHp ? EnemyUrgentPen : HairlineWhite, LeftWingShape);
  dc.DrawLine(HairlineDivider, new Point(58, 12), new Point(58, 62));

  // Shield column (icon + numeric value ONLY when known — never invents fake armor)
  if (shield is { } sh)
  {
   dc.PushTransform(new TranslateTransform(29, 26));
   dc.DrawGeometry(sh > 0 ? VeryDimWhite : null, sh > 0 ? ShieldSolidPen : ShieldOutlinePen, ShieldIcon);
   dc.Pop();
  }
  else
  {
   dc.PushTransform(new TranslateTransform(29, 36));
   dc.DrawGeometry(null, ShieldOutlinePen, ShieldIcon);
   dc.Pop();
  }
  dc.Pop();

  if (shield is { } shVal)
  {
   DrawCenteredText(dc, shVal.ToString(Inv), 0, 16.5, shVal > 0 ? WhiteBrush : DimWhite, x + 29, y + 53);
  }

  // Large crisp tabular health readout
  var hpBrush = lowHp ? EnemyAccent : overheal ? AllyAccentBright : WhiteBrush;
  DrawCenteredText(dc, hp.ToString(Inv), 0, 42.0, hpBrush, x + 131, y + 30);

  // Segmented health bar underneath (VALORANT 25/50/75 tick style)
  var barX = x + 68;
  var barY = y + 57;
  const double barW = 128.0, barH = 5.0;
  dc.DrawRectangle(TrackBg, HairlineMuted, new Rect(barX, barY, barW, barH));
  var fillRatio = Math.Clamp(hp / 100.0, 0.0, 1.0);
  if (fillRatio > 0)
   dc.DrawRectangle(hpBrush, null, new Rect(barX, barY, barW * fillRatio, barH));
  for (var seg = 1; seg <= 3; seg++)
  {
   var sx = barX + barW * (seg * 0.25);
   dc.DrawRectangle(TrackTick, null, new Rect(sx - 0.75, barY, 1.5, barH));
  }
 }

 static void DrawAbilityBar(DrawingContext dc, double cx, double y, MatchData match, int playerIndex, AgentVisual vis,
  MatchRound? round, long timeMs, AbilityData? abilities, int equippedSlot)
 {
  // Slots: C (86), Q (86), E (86), X Ultimate (114); gaps 10, 10, 12 -> total 404 px centered at cx
  ReadOnlySpan<double> widths = [86.0, 86.0, 86.0, 114.0];
  ReadOnlySpan<double> gaps = [10.0, 10.0, 12.0, 0.0];
  ReadOnlySpan<string> keys = ["C", "Q", "E", "X"];

  var (ultPoints, ultActive) = ComputeUltState(match, playerIndex, vis.UltCost, timeMs, equippedSlot == 3);
  var ultReady = ultPoints >= vis.UltCost;

  // Count recorded casts per C/Q/E slot in the current round (if AbilityData is available)
  Span<int> usedCounts = stackalloc int[3];
  if (abilities is not null && round is not null)
  {
   var codename = match.Players[playerIndex].AgentCodename;
   for (var i = 0; i < abilities.EquipmentIntervals.Count; i++)
   {
    var eq = abilities.EquipmentIntervals[i];
    if (eq.Player != playerIndex || eq.StartMs < round.StartMs || eq.StartMs >= timeMs) continue;
    if (eq.Active(timeMs)) continue;
    var slot = ResolveEquippedAbilitySlot(codename, eq.ClassName, null, null);
    if (slot is >= 0 and < 3) usedCounts[slot]++;
   }
  }

  var curX = cx - 202.0;
  for (var s = 0; s < 4; s++)
  {
   var w = widths[s];
   var isUlt = s == 3;
   var equipped = equippedSlot == s;
   var slotCx = curX + w * 0.5;

   int maxCharges, remainingCharges;
   if (isUlt)
   {
    maxCharges = vis.UltCost;
    remainingCharges = ultPoints;
   }
   else
   {
    maxCharges = vis.Charges[s];
    remainingCharges = Math.Max(equipped ? 1 : 0, maxCharges - usedCounts[s]);
   }
   var available = isUlt ? (ultReady || ultActive || equipped) : remainingCharges > 0;

   // Slot tile backing & border
   var fill = equipped ? SlotEquippedFill : (isUlt && ultReady ? SlotUltReadyFill : SlotNormalFill);
   var border = equipped ? PovBorderPen : (isUlt && ultReady ? AllyGlowPen : HairlineWhite);

   dc.PushTransform(new TranslateTransform(curX, y));
   dc.DrawGeometry(fill, border, isUlt ? SlotUltShape : SlotSmallShape);
   if (equipped)
    dc.DrawRectangle(AllyAccentBright, null, new Rect(6, 0, w - 12, 2.5));
   else if (isUlt && ultReady)
    dc.DrawRectangle(AllyAccent, null, new Rect(8, 0, w - 16, 2.0));
   dc.Pop();

   // Charge pips (C/Q/E) or segmented Ult point pips (X)
   if (isUlt)
   {
    var totalPips = Math.Clamp(vis.UltCost, 5, 9);
    var pipW = totalPips >= 8 ? 8.5 : 10.0;
    const double pipGap = 3.0, pipH = 4.5;
    var rowW = totalPips * pipW + (totalPips - 1) * pipGap;
    var px = slotCx - rowW * 0.5;
    for (var k = 0; k < totalPips; k++)
    {
     var lit = k < ultPoints || ultActive;
     var pipBrush = ultReady || ultActive ? AllyAccentBright : (lit ? WhiteBrush : VeryDimWhite);
     dc.DrawRectangle(pipBrush, null, new Rect(px + k * (pipW + pipGap), y + 7, pipW, pipH));
    }
   }
   else
   {
    var pipCount = Math.Clamp(maxCharges, 1, 4);
    var pipW = pipCount >= 3 ? 13.0 : 18.0;
    const double pipGap = 4.0, pipH = 4.0;
    var rowW = pipCount * pipW + (pipCount - 1) * pipGap;
    var px = slotCx - rowW * 0.5;
    for (var k = 0; k < pipCount; k++)
    {
     var lit = k < remainingCharges;
     dc.DrawRectangle(lit ? WhiteBrush : VeryDimWhite, null, new Rect(px + k * (pipW + pipGap), y + 7, pipW, pipH));
    }
   }

   // Crisp geometric ability vector icon
   var glyph = vis.Glyphs[s];
   if (AbilityIcons.TryGetValue(glyph, out var iconGeom))
   {
    dc.PushTransform(new TranslateTransform(slotCx, y + 39));
    dc.PushOpacity(available ? 1.0 : 0.34);
    dc.DrawGeometry(available ? (equipped || (isUlt && ultReady) ? PureWhite : WhiteBrush) : DimWhite,
     available ? IconStrokeWhite : IconStrokeDim, iconGeom);
    dc.Pop();
    dc.Pop();
   }

   // Keycap badge straddling the bottom border (C / Q / E / X)
   var capRect = new Rect(slotCx - 12, y + 65, 24, 17);
   var capFill = equipped ? PureWhite : (isUlt && ultReady ? AllyAccent : KeycapDarkFill);
   var capText = equipped || (isUlt && ultReady) ? DarkInk : WhiteBrush;
   dc.DrawRectangle(capFill, equipped || (isUlt && ultReady) ? null : KeycapBorderPen, capRect);
   DrawCenteredText(dc, keys[s], 0, 10.5, capText, slotCx, y + 73.5);

   curX += w + gaps[s];
  }
 }

 static void DrawAmmoWing(DrawingContext dc, double x, double y, ReplayFrame frame, MatchData match,
  int playerIndex, long timeMs, AgentVisual vis, RecordedWeaponState.Sample? weaponSample,
  AbilityData.Equipment? equippedAbility, int equippedSlot, SpikeData? spike, Func<string, ImageSource?>? gunOutline)
 {
  // Determine active equipment, display name, magazine/reserve, reload and ADS state
  var rawEquip = match.EquipmentAt(playerIndex, timeMs);
  if (string.IsNullOrWhiteSpace(rawEquip) || rawEquip == "unknown") rawEquip = frame.Equipment;
  var gunCode = GeneralPovWeapon.EquipmentCode(rawEquip) ?? ClassPathToGunCode(weaponSample?.ClassPath);

  var planting = spike?.PlantingBy(playerIndex, timeMs) is not null;
  var isMelee = gunCode == "Melee";
  var isAbility = equippedAbility is not null || (equippedSlot >= 0 && (gunCode is null || weaponSample?.ClassPath?.Contains("/Characters/", StringComparison.OrdinalIgnoreCase) == true));

  int? mag = weaponSample?.Magazine ?? (frame.Magazine >= 0 ? frame.Magazine : null);
  int? reserve = weaponSample?.Reserve ?? (frame.Reserve >= 0 ? frame.Reserve : null);
  if (isMelee || planting) { mag = null; reserve = null; }

  var isReloading = weaponSample?.Reload is not null;
  var isScopedOrAds = AimView.Scoped(frame) || IsZoomed(weaponSample);
  var lowThreshold = LowAmmoThreshold(gunCode);
  var lowAmmo = mag is { } mVal && mVal <= lowThreshold;

  string headerLabel;
  if (planting) headerLabel = "SPIKE";
  else if (isAbility && equippedSlot is >= 0 and < 4) headerLabel = vis.SlotNames[equippedSlot];
  else if (gunCode is not null) headerLabel = SceneActors.WeaponName(gunCode).ToUpperInvariant();
  else if (!string.IsNullOrWhiteSpace(rawEquip) && rawEquip != "unknown") headerLabel = CleanWeaponText(rawEquip).ToUpperInvariant();
  else headerLabel = "EQUIPPED";

  // Tactical diagonal /// slashes on outer right
  DrawTacticalSlashes(dc, x + 218, y + 18, count: 3);

  // Chamfered right-wing plate
  dc.PushTransform(new TranslateTransform(x, y));
  dc.DrawGeometry(lowAmmo ? ClockUrgentFill : PlateFill, lowAmmo ? EnemyUrgentPen : HairlineWhite, RightWingShape);
  dc.Pop();

  // Header line: weapon/ability name + state tag
  var nameText = MeasureText(headerLabel, 1, 10.5);
  DrawTextLeft(dc, nameText, MutedWhite, x + 16, y + 6);

  if (isReloading)
  {
   var tag = MeasureText("RELOADING", 0, 9.5);
   DrawTextLeft(dc, tag, AmberBrush, x + 196 - tag.Width, y + 6.5);
  }
  else if (isScopedOrAds)
  {
   var tag = MeasureText("ADS", 0, 9.5);
   DrawTextLeft(dc, tag, AllyAccentBright, x + 196 - tag.Width, y + 6.5);
  }

  // Main body
  if (mag is { } magCount)
  {
   var magBrush = lowAmmo ? EnemyAccent : WhiteBrush;
   var magGeom = MeasureText(magCount.ToString(Inv), 0, 41.0);
   var slashGeom = MeasureText("/", 2, 22.0);
   (Geometry Glyphs, double Width, double Height)? resGeom = reserve is { } resVal && resVal >= 0 ? MeasureText(resVal.ToString(Inv), 1, 23.0) : null;

   var contentW = magGeom.Width + (resGeom is { } rgLen ? 6 + slashGeom.Width + 5 + rgLen.Width : 0);
   var startX = x + 90 - contentW * 0.5;
   if (startX < x + 16) startX = x + 16;

   DrawTextLeft(dc, magGeom, magBrush, startX, y + 17);
   if (resGeom is { } rg)
   {
    var sx = startX + magGeom.Width + 6;
    DrawTextLeft(dc, slashGeom, VeryDimWhite, sx, y + 29);
    DrawTextLeft(dc, rg, MutedWhite, sx + slashGeom.Width + 5, y + 28.5);
   }

   // Bullet-stack glyph on right side
   dc.PushTransform(new TranslateTransform(x + 178, y + 36));
   dc.PushOpacity(lowAmmo ? 0.95 : 0.72);
   dc.DrawGeometry(lowAmmo ? EnemyAccent : WhiteBrush, null, BulletGlyph);
   dc.Pop();
   dc.Pop();

   // Bottom ammo bar (or reload progress bar)
   const double barW = 176.0, barH = 4.5;
   var barX = x + 16;
   var barY = y + 61;
   dc.DrawRectangle(TrackBg, HairlineMuted, new Rect(barX, barY, barW, barH));
   if (weaponSample?.Reload is { } rel && rel.EndMsExclusive > rel.StartMs)
   {
    var u = Math.Clamp((timeMs - rel.StartMs) / (double)(rel.EndMsExclusive - rel.StartMs), 0.0, 1.0);
    dc.DrawRectangle(AmberBrush, null, new Rect(barX, barY, barW * u, barH));
   }
   else
   {
    var maxMag = Math.Max(magCount, StandardMagazineSize(gunCode));
    var ratio = maxMag > 0 ? Math.Clamp(magCount / (double)maxMag, 0.0, 1.0) : 1.0;
    dc.DrawRectangle(magBrush, null, new Rect(barX, barY, barW * ratio, barH));
   }
  }
  else if (isMelee)
  {
   dc.PushTransform(new TranslateTransform(x + 50, y + 40));
   dc.DrawGeometry(WhiteBrush, null, KnifeIcon);
   dc.Pop();
   DrawCenteredText(dc, "KNIFE", 0, 22.0, WhiteBrush, x + 124, y + 39);
   dc.DrawRectangle(VeryDimWhite, null, new Rect(x + 16, y + 62, 176, 3));
  }
  else if (planting)
  {
   dc.PushTransform(new TranslateTransform(x + 50, y + 40));
   dc.DrawGeometry(EnemyAccent, null, SpikeCoreIcon);
   dc.Pop();
   DrawCenteredText(dc, "SPIKE", 0, 22.0, EnemyAccent, x + 124, y + 39);
   dc.DrawRectangle(EnemyAccent, null, new Rect(x + 16, y + 62, 176, 3));
  }
  else if (isAbility)
  {
   DrawCenteredText(dc, headerLabel, 0, 18.0, AllyAccentBright, x + 106, y + 39);
   dc.DrawRectangle(AllyAccent, null, new Rect(x + 16, y + 62, 176, 3));
  }
  else
  {
   // Active gun without recorded magazine count: show crisp gun silhouette + name (never fake ammo)
   var sil = gunCode is not null ? gunOutline?.Invoke(gunCode) : null;
   if (sil is not null && sil.Height > 0)
   {
    var sw = Math.Min(110.0, 26.0 * sil.Width / sil.Height);
    var sh = sw * sil.Height / sil.Width;
    dc.DrawImage(sil, new Rect(x + 106 - sw * 0.5, y + 40 - sh * 0.5, sw, sh));
   }
   else
   {
    DrawCenteredText(dc, headerLabel, 0, 20.0, WhiteBrush, x + 106, y + 39);
   }
   dc.DrawRectangle(VeryDimWhite, null, new Rect(x + 16, y + 62, 176, 3));
  }
 }

 static void DrawLoadoutRail(DrawingContext dc, double vw, double vh, ReplayFrame frame, MatchData match,
  int playerIndex, MatchRound? round, long timeMs, RecordedWeaponState? weaponState,
  RecordedWeaponState.Sample? weaponSample, int equippedSlot, SpikeData? spike, Func<string, ImageSource?>? gunOutline)
 {
  var rawEquip = match.EquipmentAt(playerIndex, timeMs);
  if (string.IsNullOrWhiteSpace(rawEquip) || rawEquip == "unknown") rawEquip = frame.Equipment;
  var currentGun = GeneralPovWeapon.EquipmentCode(rawEquip) ?? ClassPathToGunCode(weaponSample?.ClassPath);

  string? primary = null;
  string? sidearm = null;
  if (currentGun is not null) ClassifyLoadoutWeapon(currentGun, ref primary, ref sidearm);

  // Scan the player's recorded equipment intervals within this round to discover carried primary/sidearm
  if (weaponState is not null && round is not null)
  {
   try
   {
    var intervals = weaponState.EquippedIntervals(playerIndex);
    // Prefer latest observed weapon in this round up to timeMs; also inspect rest of round so slots stay populated
    for (var pass = 0; pass < 2 && (primary is null || sidearm is null); pass++)
    {
     for (var i = intervals.Count - 1; i >= 0; i--)
     {
      var iv = intervals[i];
      if (iv.EndMsExclusive < round.StartMs || iv.StartMs > round.EndMs) continue;
      if (pass == 0 && iv.StartMs > timeMs) continue;
      var code = ClassPathToGunCode(iv.ClassPath);
      if (code is not null) ClassifyLoadoutWeapon(code, ref primary, ref sidearm);
     }
    }
   }
   catch (ArgumentOutOfRangeException) { }
  }

  var carriesSpike = spike?.Carries(playerIndex, timeMs) == true || spike?.PlantingBy(playerIndex, timeMs) is not null;
  var activeSlot = spike?.PlantingBy(playerIndex, timeMs) is not null ? 4
   : equippedSlot >= 0 ? -1
   : currentGun == "Melee" ? 3
   : currentGun is not null && IsSidearm(currentGun) ? 2
   : currentGun is not null ? 1 : -1;

  // Build visible loadout rows in VALORANT order: 1 Primary, 2 Sidearm, 3 Melee, 4 Spike
  var slots = LoadoutScratch ??= new (int Slot, string Code, string Name, bool IsSpike)[4];
  var count = 0;
  if (primary is not null) slots[count++] = (1, primary, SceneActors.WeaponName(primary).ToUpperInvariant(), false);
  if (sidearm is not null) slots[count++] = (2, sidearm, SceneActors.WeaponName(sidearm).ToUpperInvariant(), false);
  slots[count++] = (3, "Melee", "KNIFE", false);
  if (carriesSpike) slots[count++] = (4, "Spike", "SPIKE", true);

  const double rowW = 176.0, rowH = 35.0, rowGap = 6.0, rightMargin = 20.0, bottomMargin = 24.0;
  var x = vw - rightMargin - rowW;
  var totalH = count * rowH + (count - 1) * rowGap;
  var y = vh - bottomMargin - totalH;

  for (var i = 0; i < count; i++)
  {
   var item = slots[i];
   var active = item.Slot == activeSlot;
   var rowRect = new Rect(x, y, rowW, rowH);
   var midY = y + rowH * 0.5;

   dc.DrawRectangle(active ? (item.IsSpike ? LoadoutSpikeBg : LoadoutActiveBg) : LoadoutIdleBg, null, rowRect);
   dc.DrawRectangle(active ? (item.IsSpike ? EnemyAccent : AllyAccent) : VeryDimWhite, null, new Rect(x + rowW - 3, y, 3, rowH));

   // Slot keycap (1 / 2 / 3 / 4)
   var capRect = new Rect(x + rowW - 24, midY - 8.5, 17, 17);
   dc.DrawRectangle(active ? PureWhite : KeycapDarkFill, active ? null : KeycapBorderPen, capRect);
   DrawCenteredText(dc, item.Slot.ToString(Inv), 0, 10.5, active ? DarkInk : MutedWhite, x + rowW - 15.5, midY);

   // Silhouette / icon + weapon label
   dc.PushOpacity(active ? 1.0 : 0.50);
   var labelText = MeasureText(item.Name, 1, 10.5);
   var labelX = x + rowW - 32 - labelText.Width;
   DrawTextLeft(dc, labelText, item.IsSpike && active ? EnemyAccent : WhiteBrush, labelX, midY - labelText.Height * 0.5);

   var iconRight = labelX - 10;
   if (item.IsSpike)
   {
    dc.PushTransform(new TranslateTransform(iconRight - 10, midY));
    dc.DrawGeometry(EnemyAccent, null, SpikeSmallBadge);
    dc.Pop();
   }
   else if (item.Code == "Melee")
   {
    dc.PushTransform(new TranslateTransform(iconRight - 16, midY));
    dc.DrawGeometry(WhiteBrush, null, KnifeIcon);
    dc.Pop();
   }
   else
   {
    var sil = gunOutline?.Invoke(item.Code);
    if (sil is not null && sil.Height > 0)
    {
     var sw = Math.Min(64.0, 19.0 * sil.Width / sil.Height);
     var sh = sw * sil.Height / sil.Width;
     dc.DrawImage(sil, new Rect(iconRight - sw, midY - sh * 0.5, sw, sh));
    }
    else
    {
     dc.PushTransform(new TranslateTransform(iconRight - 18, midY));
     dc.DrawGeometry(WhiteBrush, null, GenericGunIcon);
     dc.Pop();
    }
   }
   dc.Pop();

   y += rowH + rowGap;
  }
 }

 static void DrawSpikeActionBar(DrawingContext dc, double cx, double y, int playerIndex, long timeMs, SpikeData? spike)
 {
  if (spike is null) return;

  bool isPlant;
  double progress;
  double remainingSec;
  bool hasHalfCheckpoint = false;

  if (spike.PlantingBy(playerIndex, timeMs) is { } plant && plant.EndMs > plant.StartMs)
  {
   isPlant = true;
   var elapsed = Math.Max(0, timeMs - plant.StartMs);
   progress = Math.Clamp(elapsed / (double)SpikeData.PlantMs, 0.0, 1.0);
   remainingSec = Math.Max(0, (SpikeData.PlantMs - elapsed) / 1000.0);
  }
  else if (spike.DefusingBy(playerIndex, timeMs) is { } defuse && defuse.EndMs > defuse.StartMs)
  {
   isPlant = false;
   hasHalfCheckpoint = true;
   var planted = spike.PlantedAt(timeMs);
   var resumedFromHalf = planted?.HalfMs is { } h && h <= defuse.StartMs;
   var baseMs = resumedFromHalf ? SpikeData.DefuseMs * 0.5 : 0.0;
   var elapsed = baseMs + Math.Max(0, timeMs - defuse.StartMs);
   progress = Math.Clamp(elapsed / SpikeData.DefuseMs, 0.0, 1.0);
   remainingSec = Math.Max(0, (SpikeData.DefuseMs - elapsed) / 1000.0);
  }
  else
  {
   return;
  }

  var accent = isPlant ? EnemyAccent : AllyAccent;
  var border = isPlant ? EnemyUrgentPen : AllyGlowPen;
  var leftX = cx - 145.0;

  dc.PushTransform(new TranslateTransform(leftX, y));
  dc.DrawGeometry(PlateFill, border, ProgressPlateShape);
  dc.Pop();

  var label = isPlant ? "PLANTING SPIKE" : "DEFUSING SPIKE";
  var labelText = MeasureText(label, 0, 11.5);
  var secText = MeasureText(remainingSec.ToString("0.0", Inv) + "s", 0, 11.5);
  DrawTextLeft(dc, labelText, accent, leftX + 16, y + 7);
  DrawTextLeft(dc, secText, WhiteBrush, leftX + 274 - secText.Width, y + 7);

  var barRect = new Rect(leftX + 16, y + 27, 258, 7);
  dc.DrawRectangle(TrackBg, HairlineMuted, barRect);
  if (progress > 0)
   dc.DrawRectangle(accent, null, new Rect(barRect.X, barRect.Y, barRect.Width * progress, barRect.Height));

  // VALORANT's iconic 50% defuse checkpoint tick
  if (hasHalfCheckpoint)
  {
   var halfX = barRect.X + barRect.Width * 0.5;
   dc.DrawRectangle(PureWhite, null, new Rect(halfX - 1.0, barRect.Y - 2.5, 2.0, barRect.Height + 5.0));
  }
 }

 // ---- 4. Dead / Eliminated POV Spectator Banner

 static void DrawDeadSpectatorBanner(DrawingContext dc, double cx, double vh, MatchData match,
  int playerIndex, long timeMs, char allyTeam)
 {
  var p = match.Players[playerIndex];
  var teamAccent = match.TeamsKnown ? (p.Team == allyTeam ? AllyAccent : EnemyAccent) : NeutralAccent;
  var killsSoFar = CountKillsUntil(match, playerIndex, timeMs);
  var deathsSoFar = CountDeathsUntil(match, playerIndex, timeMs);

  var leftX = cx - 180.0;
  var topY = vh - 66.0;

  dc.PushTransform(new TranslateTransform(leftX, topY));
  dc.DrawGeometry(DeadBannerFill, HairlineWhite, DeadBannerShape);
  dc.DrawRectangle(teamAccent, null, new Rect(0, 10, 3.5, 24));
  dc.Pop();

  DrawMiniAgentBadge(dc, leftX + 14, topY + 11, 22, p);

  var agentName = MeasureText(CleanAgentName(p).ToUpperInvariant(), 0, 15.0);
  DrawTextLeft(dc, agentName, WhiteBrush, leftX + 44, topY + 12.5);

  var statusText = MeasureText("ELIMINATED", 0, 10.5);
  var statusX = leftX + 44 + agentName.Width + 10;
  dc.DrawRectangle(ClockUrgentFill, EnemyBorderPen, new Rect(statusX, topY + 13.5, statusText.Width + 12, 17));
  DrawTextLeft(dc, statusText, EnemyAccent, statusX + 6, topY + 15.5);

  var kdText = MeasureText($"K {killsSoFar}  ·  D {deathsSoFar}", 1, 12.0);
  DrawTextLeft(dc, kdText, MutedWhite, leftX + 344 - kdText.Width, topY + 14.5);
 }

 // Sandbox Actor POV fallback (when all base-demo players are hidden in a captured actor take)
 static void DrawSandboxActorBottomHud(DrawingContext dc, double cx, double vw, double vh, ActorView actor,
  long timeMs, Func<string, ImageSource?>? gunOutline, int? healthOverride, int? shieldOverride)
 {
  var bottomTop = vh - 96.0;
  var vis = GetAgentVisual(actor.Agent, AgentDisplayNames.Name(actor.Agent));
  DrawHealthWing(dc, cx - 446.0, bottomTop, Math.Clamp(healthOverride ?? 100, 0, 150), shieldOverride);

  // Ability bar with agent's signature glyphs
  ReadOnlySpan<double> widths = [86.0, 86.0, 86.0, 114.0];
  ReadOnlySpan<double> gaps = [10.0, 10.0, 12.0, 0.0];
  ReadOnlySpan<string> keys = ["C", "Q", "E", "X"];
  var curX = cx - 202.0;
  for (var s = 0; s < 4; s++)
  {
   var w = widths[s];
   var isUlt = s == 3;
   var slotCx = curX + w * 0.5;
   dc.PushTransform(new TranslateTransform(curX, bottomTop));
   dc.DrawGeometry(SlotNormalFill, HairlineWhite, isUlt ? SlotUltShape : SlotSmallShape);
   dc.Pop();
   if (AbilityIcons.TryGetValue(vis.Glyphs[s], out var iconGeom))
   {
    dc.PushTransform(new TranslateTransform(slotCx, bottomTop + 39));
    dc.DrawGeometry(WhiteBrush, IconStrokeWhite, iconGeom);
    dc.Pop();
   }
   dc.DrawRectangle(KeycapDarkFill, KeycapBorderPen, new Rect(slotCx - 12, bottomTop + 65, 24, 17));
   DrawCenteredText(dc, keys[s], 0, 10.5, WhiteBrush, slotCx, bottomTop + 73.5);
   curX += w + gaps[s];
  }

  // Right weapon plate
  var rx = cx + 234.0;
  var gunCode = GeneralPovWeapon.EquipmentCode(actor.Weapon);
  var weaponLabel = (gunCode is not null ? SceneActors.WeaponName(gunCode) : actor.Weapon).ToUpperInvariant();
  var reloading = actor.ReloadStartMs >= 0 && timeMs >= actor.ReloadStartMs && timeMs < actor.ReloadEndMs;

  DrawTacticalSlashes(dc, rx + 218, bottomTop + 18, count: 3);
  dc.PushTransform(new TranslateTransform(rx, bottomTop));
  dc.DrawGeometry(PlateFill, HairlineWhite, RightWingShape);
  dc.Pop();

  var nameText = MeasureText(weaponLabel, 1, 10.5);
  DrawTextLeft(dc, nameText, MutedWhite, rx + 16, bottomTop + 6);
  if (reloading)
  {
   var t = MeasureText("RELOADING", 0, 9.5);
   DrawTextLeft(dc, t, AmberBrush, rx + 196 - t.Width, bottomTop + 6.5);
  }
  else if (actor.Ads > 0.5)
  {
   var t = MeasureText("ADS", 0, 9.5);
   DrawTextLeft(dc, t, AllyAccentBright, rx + 196 - t.Width, bottomTop + 6.5);
  }

  if (gunCode == "Melee")
  {
   dc.PushTransform(new TranslateTransform(rx + 50, bottomTop + 40));
   dc.DrawGeometry(WhiteBrush, null, KnifeIcon);
   dc.Pop();
   DrawCenteredText(dc, "KNIFE", 0, 22.0, WhiteBrush, rx + 124, bottomTop + 39);
  }
  else
  {
   var sil = gunCode is not null ? gunOutline?.Invoke(gunCode) : null;
   if (sil is not null && sil.Height > 0)
   {
    var sw = Math.Min(110.0, 26.0 * sil.Width / sil.Height);
    var sh = sw * sil.Height / sil.Width;
    dc.DrawImage(sil, new Rect(rx + 106 - sw * 0.5, bottomTop + 40 - sh * 0.5, sw, sh));
   }
   else
   {
    DrawCenteredText(dc, weaponLabel, 0, 20.0, WhiteBrush, rx + 106, bottomTop + 39);
   }
  }
  dc.DrawRectangle(VeryDimWhite, null, new Rect(rx + 16, bottomTop + 62, 176, 3));

  // Minimal loadout rail
  var lx = vw - 196.0;
  var ly = vh - 60.0;
  dc.DrawRectangle(LoadoutActiveBg, null, new Rect(lx, ly, 176, 35));
  dc.DrawRectangle(AllyAccent, null, new Rect(lx + 173, ly, 3, 35));
  var slotNum = gunCode == "Melee" ? "3" : (gunCode is not null && IsSidearm(gunCode) ? "2" : "1");
  dc.DrawRectangle(PureWhite, null, new Rect(lx + 152, ly + 9, 17, 17));
  DrawCenteredText(dc, slotNum, 0, 10.5, DarkInk, lx + 160.5, ly + 17.5);
  var rLabel = MeasureText(weaponLabel, 1, 10.5);
  DrawTextLeft(dc, rLabel, WhiteBrush, lx + 144 - rLabel.Width, ly + 17.5 - rLabel.Height * 0.5);
 }

 // ---- Clock & round-phase computation (reads optional combat_start_ms from match-data.json fail-soft)

 readonly record struct ClockInfo(string Text, bool BuyPhase, bool Urgent, bool RoundEnd, bool ShowTenths);

 static ClockInfo ComputeClockState(MatchData match, MatchRound? round, long timeMs, SpikeData.Planted? planted, bool spikeActive)
 {
  if (round is null) return new("0:00", false, false, false, false);
  if (spikeActive) return new("", false, true, false, false);

  // Round end phase (post-round countdown)
  if (round.EndPhaseMs >= 0 && timeMs >= round.EndPhaseMs)
  {
   var left = Math.Max(0, round.EndMs - timeMs);
   return new(FormatClock(left, tenths: false), false, false, true, false);
  }

  var combatStartMs = CombatStartForRound(match, round);
  if (timeMs < combatStartMs)
  {
   var buyLeft = Math.Max(0, combatStartMs - timeMs);
   return new(FormatClock(buyLeft, tenths: false), true, false, false, false);
  }

  // Spike defused before end_phase_ms edge
  if (planted?.DefusedMs is { } defMs && timeMs >= defMs)
  {
   var left = Math.Max(0, round.EndMs - timeMs);
   return new(FormatClock(left, tenths: false), false, false, true, false);
  }

  var combatElapsed = Math.Max(0, timeMs - combatStartMs);
  var remaining = Math.Max(0, CombatDurationMs - combatElapsed);
  var showTenths = remaining < 10_000;
  return new(FormatClock(remaining, tenths: showTenths), false, remaining <= 20_000, false, showTenths);
 }

 static string FormatClock(long ms, bool tenths)
 {
  if (ms < 0) ms = 0;
  if (tenths)
  {
   var sec = ms / 1000;
   var centi = (ms % 1000) / 10;
   return string.Create(Inv, $"{sec}.{centi:00}");
  }
  var totalSec = (ms + 999) / 1000;
  return string.Create(Inv, $"{totalSec / 60}:{totalSec % 60:00}");
 }

 static long CombatStartForRound(MatchData match, MatchRound round)
 {
  var table = CombatStartCache.GetValue(match, LoadCombatStarts).Values;
  var idx = round.Number - 1;
  if (table is not null && idx >= 0 && idx < table.Length && table[idx] >= round.StartMs && table[idx] <= round.EndMs)
   return table[idx];

  // Fail-soft fallback when match-data.json has no combat_start_ms: standard VALORANT buy phase (45s on R1/side switch, 30s otherwise),
  // clamped so we never report buy phase after the first kill of that round.
  var isSideSwitch = idx == 0 || (idx > 0 && idx < match.Rounds.Count && match.Rounds[idx - 1].Attackers != round.Attackers && MatchTeams.Known(round.Attackers));
  var buyMs = isSideSwitch ? 45_000L : 30_000L;
  var endCap = round.EndPhaseMs >= 0 ? round.EndPhaseMs : round.EndMs;
  if (endCap - round.StartMs <= buyMs + 5000) return round.StartMs;

  var candidate = round.StartMs + buyMs;
  foreach (var k in match.Kills)
  {
   if (k.TimeMs < round.StartMs) continue;
   if (k.TimeMs > endCap) break;
   if (k.TimeMs < candidate) return round.StartMs;
   break;
  }
  return candidate;
 }

 static RoundStarts LoadCombatStarts(MatchData match)
 {
  try
  {
   var pack = ReplayPacks.Active;
   if (match.SourceMatchSha256 is not null && !string.Equals(pack.MatchDataSha256, match.SourceMatchSha256, StringComparison.OrdinalIgnoreCase))
    return new(null);
   var path = Path.Combine(pack.MatchDirectory, "match-data.json");
   if (!File.Exists(path)) return new(null);
   using var stream = File.OpenRead(path);
   using var doc = JsonDocument.Parse(stream);
   if (!doc.RootElement.TryGetProperty("rounds", out var roundsEl) || roundsEl.ValueKind != JsonValueKind.Array)
    return new(null);
   var arr = new long[roundsEl.GetArrayLength()];
   var i = 0;
   foreach (var r in roundsEl.EnumerateArray())
   {
    arr[i++] = r.TryGetProperty("combat_start_ms", out var cs) && cs.ValueKind == JsonValueKind.Number
     ? cs.GetInt64()
     : -1;
   }
   return new(arr.Length == match.Rounds.Count ? arr : null);
  }
  catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
  {
   return new(null);
  }
 }

 // ---- Replay data helpers (fail-soft, zero throws)

 static (SpikeData? Spike, AbilityData? Abilities, RecordedWeaponState? WeaponState) ResolveActiveLayers()
 {
  var active = ReplayPacks.Active;
  lock (LayerGate)
  {
   if (ReferenceEquals(CachedLayerPack, active))
    return (CachedSpike, CachedAbilities, CachedWeaponState);

   CachedLayerPack = active;
   CachedSpike = null;
   CachedAbilities = null;
   CachedWeaponState = null;

   try { if (SpikeData.Available) CachedSpike = SpikeData.LoadBundled(); }
   catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }

   try { if (AbilityData.Available) CachedAbilities = AbilityData.LoadBundled(); }
   catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }

   try { if (RecordedWeaponState.Available) CachedWeaponState = RecordedWeaponState.LoadBundled(); }
   catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }

   return (CachedSpike, CachedAbilities, CachedWeaponState);
  }
 }

 static RecordedWeaponState.Sample? SafeWeaponAt(RecordedWeaponState? state, int player, long timeMs)
 {
  if (state is null || player < 0) return null;
  try { return state.At(player, timeMs); }
  catch (ArgumentOutOfRangeException) { return null; }
 }

 static char ResolveAllyTeam(MatchData match, int watchedPlayer)
 {
  if (!match.TeamsKnown) return '?';
  if (watchedPlayer >= 0 && watchedPlayer < match.Players.Count && MatchTeams.Known(match.Players[watchedPlayer].Team))
   return match.Players[watchedPlayer].Team;
  if (match.RecordingPlayer >= 0 && match.RecordingPlayer < match.Players.Count && MatchTeams.Known(match.Players[match.RecordingPlayer].Team))
   return match.Players[match.RecordingPlayer].Team;
  return 'A';
 }

 static (List<int> Left, List<int> Right) SplitTeams(MatchData match, char allyTeam, char enemyTeam)
 {
  var left = new List<int>(5);
  var right = new List<int>(5);
  if (match.TeamsKnown && MatchTeams.Known(allyTeam))
  {
   for (var i = 0; i < match.Players.Count; i++)
   {
    var t = match.Players[i].Team;
    if (t == allyTeam) left.Add(i);
    else if (t == enemyTeam) right.Add(i);
    else if (left.Count <= right.Count) left.Add(i);
    else right.Add(i);
   }
  }
  else
  {
   var half = (match.Players.Count + 1) / 2;
   for (var i = 0; i < match.Players.Count; i++)
   {
    if (i < half) left.Add(i);
    else right.Add(i);
   }
  }
  return (left, right);
 }

 static (int Points, bool Active) ComputeUltState(MatchData match, int playerIndex, int ultCost, long timeMs, bool xEquipped)
 {
  // Compute earned ultimate points from recorded kills, deaths, spike plants/defuses, and ult activations
  var points = 0;
  var active = xEquipped;
  var lastUltMs = long.MinValue;

  // Merge timeline events and deaths chronologically up to timeMs
  // Kills (+1), Deaths (+1), Plants (+1), Defuses (+1), Ult casts (reset to 0)
  // Collect timestamps for this player (typically < 40 total across an entire match)
  var lastResetMs = -1L;
  foreach (var ev in match.TimelineEvents)
  {
   if (ev.TimeMs > timeMs) break;
   if (ev.Kind == MatchEventKind.Ultimate && ev.Player == playerIndex)
   {
    lastResetMs = ev.TimeMs;
    lastUltMs = ev.TimeMs;
   }
  }

  if (lastUltMs >= 0 && timeMs - lastUltMs < 7000) active = true;

  // Count points earned strictly after lastResetMs up to timeMs (reset on half-time side switch too)
  var halfResetMs = -1L;
  for (var r = 1; r < match.Rounds.Count; r++)
  {
   var prev = match.Rounds[r - 1];
   var cur = match.Rounds[r];
   if (cur.StartMs > timeMs) break;
   if (MatchTeams.Known(prev.Attackers) && MatchTeams.Known(cur.Attackers) && prev.Attackers != cur.Attackers)
    halfResetMs = cur.StartMs;
  }
  var floorMs = Math.Max(lastResetMs, halfResetMs);

  foreach (var k in match.Kills)
  {
   if (k.TimeMs > timeMs) break;
   if (k.TimeMs > floorMs && k.Killer == playerIndex && k.Victim != playerIndex) points++;
  }
  foreach (var d in match.Deaths)
  {
   if (d.TimeMs > timeMs) break;
   if (d.TimeMs > floorMs && d.Victim == playerIndex) points++;
  }
  foreach (var ev in match.TimelineEvents)
  {
   if (ev.TimeMs > timeMs) break;
   if (ev.TimeMs > floorMs && ev.Player == playerIndex && ev.Kind is MatchEventKind.SpikePlant or MatchEventKind.SpikeDefuse)
    points++;
  }

  // If the player casts their ultimate shortly after timeMs in the same round, we know it was already ready
  if (points < ultCost && match.RoundAt(timeMs) is { } curRound)
  {
   foreach (var ev in match.TimelineEvents)
   {
    if (ev.TimeMs <= timeMs) continue;
    if (ev.TimeMs > curRound.EndMs) break;
    if (ev.Kind == MatchEventKind.Ultimate && ev.Player == playerIndex)
    {
     points = ultCost;
     break;
    }
   }
  }

  if (xEquipped) points = ultCost;
  return (Math.Clamp(points, 0, ultCost), active);
 }

 static bool IsUltReady(MatchData match, int playerIndex, long timeMs)
 {
  var p = match.Players[playerIndex];
  var vis = GetAgentVisual(p.AgentCodename, p.AgentName);
  var (pts, _) = ComputeUltState(match, playerIndex, vis.UltCost, timeMs, false);
  return pts >= vis.UltCost;
 }

 static int CountKillsUntil(MatchData match, int playerIndex, long timeMs)
 {
  var n = 0;
  foreach (var k in match.Kills)
  {
   if (k.TimeMs > timeMs) break;
   if (k.Killer == playerIndex && k.Victim != playerIndex) n++;
  }
  return n;
 }

 static int CountDeathsUntil(MatchData match, int playerIndex, long timeMs)
 {
  var n = 0;
  foreach (var d in match.Deaths)
  {
   if (d.TimeMs > timeMs) break;
   if (d.Victim == playerIndex) n++;
  }
  return n;
 }

 // Maps recorded UE ability class names & weapon class paths to actual VALORANT default HUD slots: 0=C, 1=Q, 2=E, 3=X, -1=none.
 static int ResolveEquippedAbilitySlot(string codename, string? abilityClass, string? weaponClassPath, string? matchEquipment)
 {
  // Chamber gun abilities appear in RecordedWeaponState.ClassPath rather than AbilityData.EquipmentIntervals
  if (weaponClassPath is { Length: > 0 } wcp && wcp.Contains("/Characters/", StringComparison.OrdinalIgnoreCase))
  {
   if (wcp.Contains("Ability_X", StringComparison.OrdinalIgnoreCase) || wcp.Contains("Sniper", StringComparison.OrdinalIgnoreCase)) return 3;
   if (wcp.Contains("Ability_Q", StringComparison.OrdinalIgnoreCase) || wcp.Contains("Pistol", StringComparison.OrdinalIgnoreCase)) return 1;
  }

  var name = !string.IsNullOrWhiteSpace(abilityClass) ? abilityClass
   : matchEquipment is { Length: > 0 } eq && eq.StartsWith("Ability_", StringComparison.OrdinalIgnoreCase) ? eq
   : null;
  if (name is null) return -1;
  if (name.Contains("Melee", StringComparison.OrdinalIgnoreCase)) return -1;

  // Agent-accurate mappings where UE's internal letter differs from default VALORANT keybinds (C/Q/E/X)
  if (codename.Equals("Hunter", StringComparison.OrdinalIgnoreCase))
  {
   if (name.Contains("Reveal", StringComparison.OrdinalIgnoreCase) || name.Contains("Signature", StringComparison.OrdinalIgnoreCase)) return 2; // E Recon Bolt
   if (name.Contains("Shock", StringComparison.OrdinalIgnoreCase) || name.Contains("Explosive", StringComparison.OrdinalIgnoreCase)) return 1; // Q Shock Bolt
   if (name.Contains("Drone", StringComparison.OrdinalIgnoreCase)) return 0; // C Owl Drone
   if (name.Contains("_X_", StringComparison.OrdinalIgnoreCase) || name.Contains("Fury", StringComparison.OrdinalIgnoreCase)) return 3; // X Hunter's Fury
  }
  else if (codename.Equals("Thorne", StringComparison.OrdinalIgnoreCase))
  {
   if (name.Contains("Wall", StringComparison.OrdinalIgnoreCase)) return 0; // C Barrier Orb
   if (name.Contains("Slow", StringComparison.OrdinalIgnoreCase)) return 1; // Q Slow Orb
   if (name.Contains("Heal", StringComparison.OrdinalIgnoreCase)) return 2; // E Healing Orb
   if (name.Contains("Res", StringComparison.OrdinalIgnoreCase) || name.Contains("_X_", StringComparison.OrdinalIgnoreCase)) return 3; // X Resurrection
  }
  else if (codename.Equals("Smonk", StringComparison.OrdinalIgnoreCase))
  {
   if (name.Contains("Armor", StringComparison.OrdinalIgnoreCase)) return 0; // C Pick-Me-Up
   if (name.Contains("Knife", StringComparison.OrdinalIgnoreCase) || name.Contains("Debuff", StringComparison.OrdinalIgnoreCase)) return 1; // Q Meddle
   if (name.Contains("Smoke", StringComparison.OrdinalIgnoreCase)) return 2; // E Ruse
   if (name.Contains("Res", StringComparison.OrdinalIgnoreCase) || name.Contains("_X_", StringComparison.OrdinalIgnoreCase)) return 3; // X Not Dead Yet
  }
  else if (codename.Equals("Iris", StringComparison.OrdinalIgnoreCase))
  {
   if (name.Contains("Thumper", StringComparison.OrdinalIgnoreCase)) return 0;
   if (name.Contains("Harmonize", StringComparison.OrdinalIgnoreCase)) return 1;
   if (name.Contains("Smoke", StringComparison.OrdinalIgnoreCase)) return 2;
   if (name.Contains("_X_", StringComparison.OrdinalIgnoreCase) || name.Contains("Sonic", StringComparison.OrdinalIgnoreCase)) return 3;
  }

  // Standard VALORANT UE convention: _4_ / _C_ -> C (0), _Q_ -> Q (1), _E_ -> E (2), _X_ -> X (3)
  if (name.Contains("_X_", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_X", StringComparison.OrdinalIgnoreCase)) return 3;
  if (name.Contains("_E_", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_E", StringComparison.OrdinalIgnoreCase)) return 2;
  if (name.Contains("_Q_", StringComparison.OrdinalIgnoreCase) || name.EndsWith("_Q", StringComparison.OrdinalIgnoreCase)) return 1;
  if (name.Contains("_C_", StringComparison.OrdinalIgnoreCase) || name.Contains("_4_", StringComparison.OrdinalIgnoreCase)) return 0;
  return -1;
 }

 static string? ClassPathToGunCode(string? classPath)
 {
  if (string.IsNullOrWhiteSpace(classPath)) return null;
  var slash = classPath.LastIndexOf('/');
  var seg = slash >= 0 ? classPath[(slash + 1)..] : classPath;
  if (seg.EndsWith("_C", StringComparison.Ordinal)) seg = seg[..^2];
  return GeneralPovWeapon.EquipmentCode(seg);
 }

 static bool IsSidearm(string code) => code is "BasePistol" or "Luger" or "Revolver" or "Slim" or "AutoPistol" or "Compact";

 static void ClassifyLoadoutWeapon(string code, ref string? primary, ref string? sidearm)
 {
  if (code == "Melee") return;
  if (IsSidearm(code)) sidearm ??= code;
  else primary ??= code;
 }

 static bool IsZoomed(RecordedWeaponState.Sample? sample)
 {
  if (sample is null) return false;
  if (sample.Projection?.TargetZoomLevel is > 0) return true;
  if (sample.ZoomState?.Name is { Length: > 0 } zn &&
      zn.Contains("Zoom", StringComparison.OrdinalIgnoreCase) &&
      !zn.Contains("Unzoom", StringComparison.OrdinalIgnoreCase) &&
      !zn.Contains("Inactive", StringComparison.OrdinalIgnoreCase))
   return true;
  return false;
 }

 static int StandardMagazineSize(string? code) => code switch
 {
  "AK" => 25, "Carbine" => 30, "Burst" => 24, "DMR" => 12, "BattleRifle" => 20,
  "LMG" => 50, "HMG" => 100, "MP5" => 30, "Vector" => 20,
  "BasePistol" => 12, "Luger" => 15, "Revolver" => 6, "Slim" => 2, "AutoPistol" => 13, "Compact" => 8,
  "Boltsniper" => 5, "Leversniper" => 5, "DoubleSniper" => 2, "PumpShotgun" => 5, "AutoShotgun" => 5,
  _ => 25
 };

 static int LowAmmoThreshold(string? code) => code switch
 {
  "Slim" or "DoubleSniper" => 1,
  "Boltsniper" or "Leversniper" or "PumpShotgun" or "AutoShotgun" or "Revolver" => 2,
  "Compact" or "DMR" or "BasePistol" or "AutoPistol" => 3,
  "Luger" => 4,
  "LMG" => 12,
  "HMG" => 20,
  _ => 6
 };

 static (string? Code, string Label) ResolveKillWeapon(string rawWeapon)
 {
  if (string.IsNullOrWhiteSpace(rawWeapon) || rawWeapon.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
   return (null, "ELIM");
  if (rawWeapon.StartsWith("Ability_", StringComparison.OrdinalIgnoreCase))
   return rawWeapon.Contains("Melee", StringComparison.OrdinalIgnoreCase) ? (null, "KNIFE") : (null, "ABILITY");
  var code = GeneralPovWeapon.EquipmentCode(rawWeapon);
  if (code == "Melee") return (null, "KNIFE");
  if (code is { Length: > 0 }) return (code, SceneActors.WeaponName(code).ToUpperInvariant());
  return (null, CleanWeaponText(rawWeapon).ToUpperInvariant());
 }

 static string CleanWeaponText(string raw)
 {
  var paren = raw.IndexOf(" (", StringComparison.Ordinal);
  return (paren > 0 ? raw[..paren] : raw).Trim();
 }

 static string CleanAgentName(MatchPlayer p)
 {
  if (!string.IsNullOrWhiteSpace(p.AgentName)) return p.AgentName;
  var fromLabel = TimelineInk.Agent(p.Label);
  return !string.IsNullOrWhiteSpace(fromLabel) ? fromLabel : AgentDisplayNames.Name(p.AgentCodename);
 }

 // ---- Optional Agent Portrait PNG Loader (cached once, zero disk I/O per frame, fail-soft)

 static BitmapSource? TryLoadAgentPortrait(string codename, string displayName)
 {
  var key = string.IsNullOrWhiteSpace(codename) ? displayName : codename;
  if (string.IsNullOrWhiteSpace(key)) return null;
  return PortraitCache.GetOrAdd(key, _ => FindPortraitBitmap(codename, displayName));
 }

 static BitmapSource? FindPortraitBitmap(string codename, string displayName)
 {
  var baseDir = AppContext.BaseDirectory;
  var safeDisplay = displayName.Replace("/", "", StringComparison.Ordinal).Replace("\\", "", StringComparison.Ordinal).Trim();
  var candidates = new List<string>(10)
  {
   Path.Combine(baseDir, "assets", "agents", codename + ".png"),
   Path.Combine(baseDir, "assets", "agents", safeDisplay + ".png"),
   Path.Combine(baseDir, "source-players", "portraits", codename + ".png"),
   Path.Combine(baseDir, "source-players", "portraits", safeDisplay + ".png"),
   Path.Combine(baseDir, "source-players", "agents", codename, "portrait.png"),
   Path.Combine(baseDir, "source-players", "agents", codename, "icon.png")
  };

  try
  {
   foreach (var pack in ReplayPacks.Agents)
   {
    candidates.Add(Path.Combine(pack.Root, "portraits", codename + ".png"));
    candidates.Add(Path.Combine(pack.Root, codename, "portrait.png"));
   }
  }
  catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { }

  foreach (var path in candidates)
  {
   if (!File.Exists(path)) continue;
   try
   {
    var bmp = new BitmapImage();
    bmp.BeginInit();
    bmp.CacheOption = BitmapCacheOption.OnLoad;
    bmp.UriSource = new Uri(path, UriKind.Absolute);
    bmp.DecodePixelWidth = 96;
    bmp.EndInit();
    bmp.Freeze();
    return bmp;
   }
   catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException) { }
  }
  return null;
 }

 // ---- Text & geometric drawing helpers (frozen cached glyph geometry)

 static (Geometry Glyphs, double Width, double Height) MeasureText(string text, int faceIndex, double size)
 {
  var quantized = (int)Math.Round(size * 10.0);
  var key = (text, faceIndex, quantized);
  lock (TextCacheGate)
  {
   if (TextCache.TryGetValue(key, out var hit)) return hit;
   var ft = new FormattedText(text, Inv, FlowDirection.LeftToRight, Faces[faceIndex], quantized / 10.0, Brushes.White, 1.0);
   var geom = ft.BuildGeometry(new Point(0, 0));
   geom.Freeze();
   var entry = (geom, ft.WidthIncludingTrailingWhitespace, ft.Height);
   if (TextCache.Count >= 2048) TextCache.Clear();
   TextCache[key] = entry;
   return entry;
  }
 }

 static void DrawTextLeft(DrawingContext dc, (Geometry Glyphs, double Width, double Height) item, Brush brush, double x, double y)
 {
  dc.PushTransform(new TranslateTransform(x, y));
  dc.DrawGeometry(brush, null, item.Glyphs);
  dc.Pop();
 }

 static void DrawCenteredText(DrawingContext dc, string text, int faceIndex, double size, Brush brush, double cx, double cy)
 {
  var item = MeasureText(text, faceIndex, size);
  DrawTextLeft(dc, item, brush, cx - item.Width * 0.5, cy - item.Height * 0.5);
 }

 static void DrawTacticalSlashes(DrawingContext dc, double x, double y, int count)
 {
  for (var i = 0; i < count; i++)
  {
   var oy = y + i * 14.0;
   dc.PushTransform(new TranslateTransform(x, oy));
   dc.DrawGeometry(TacticalSlashBrush, null, PolySlash);
   dc.Pop();
  }
 }

 static string BuildStateKey(ReplayFrame? frame, MatchData? match, int watchedPlayer, bool? isPlayerView,
  int? healthOverride, int? shieldOverride, bool includeKillFeed, bool hasGunOutline)
 {
  if (frame is null || match is null) return "";
  return string.Create(Inv, $"{RuntimeHelpers.GetHashCode(match)}|{frame.TimeMs}|{watchedPlayer}|{(isPlayerView.HasValue ? (isPlayerView.Value ? 1 : 0) : -1)}|{frame.Pov}|{frame.Equipment}|{frame.Magazine}|{frame.Reserve}|{healthOverride}|{shieldOverride}|{(includeKillFeed ? 1 : 0)}|{(hasGunOutline ? 1 : 0)}|{match.Players.Count}");
 }

 // ---- Static vector icon builders (100% clean-room geometric VALORANT-style tactical glyphs)

 static StreamGeometry BuildSpikeCoreGeometry()
 {
  var g = new StreamGeometry();
  using (var c = g.Open())
  {
   // Top spike crown chevron
   c.BeginFigure(new Point(0, -14), true, true);
   c.LineTo(new Point(6, -6), true, false);
   c.LineTo(new Point(0, -2), true, false);
   c.LineTo(new Point(-6, -6), true, false);
   // Left wing
   c.BeginFigure(new Point(-12, -1), true, true);
   c.LineTo(new Point(-4, -3), true, false);
   c.LineTo(new Point(-3, 7), true, false);
   c.LineTo(new Point(-10, 4), true, false);
   // Right wing
   c.BeginFigure(new Point(12, -1), true, true);
   c.LineTo(new Point(4, -3), true, false);
   c.LineTo(new Point(3, 7), true, false);
   c.LineTo(new Point(10, 4), true, false);
   // Base prong
   c.BeginFigure(new Point(0, 6), true, true);
   c.LineTo(new Point(4.5, 11), true, false);
   c.LineTo(new Point(0, 14), true, false);
   c.LineTo(new Point(-4.5, 11), true, false);
  }
  g.Freeze();
  return g;
 }

 static StreamGeometry BuildBulletsGeometry()
 {
  var g = new StreamGeometry();
  using (var c = g.Open())
  {
   for (var i = 0; i < 3; i++)
   {
    var bx = (i - 1) * 6.0;
    c.BeginFigure(new Point(bx - 1.8, 8), true, true);
    c.LineTo(new Point(bx - 1.8, -3), true, false);
    c.LineTo(new Point(bx, -8), true, false);
    c.LineTo(new Point(bx + 1.8, -3), true, false);
    c.LineTo(new Point(bx + 1.8, 8), true, false);
   }
  }
  g.Freeze();
  return g;
 }

 static StreamGeometry BuildPortraitSilhouetteGeometry()
 {
  var g = new StreamGeometry();
  using (var c = g.Open())
  {
   // Geometric stylized tactical bust (head hex + angled shoulders)
   c.BeginFigure(new Point(0, -11), true, true);
   c.LineTo(new Point(5.5, -7.5), true, false);
   c.LineTo(new Point(5, -1), true, false);
   c.LineTo(new Point(0, 2), true, false);
   c.LineTo(new Point(-5, -1), true, false);
   c.LineTo(new Point(-5.5, -7.5), true, false);

   c.BeginFigure(new Point(-13, 12), true, true);
   c.LineTo(new Point(-10, 4.5), true, false);
   c.LineTo(new Point(0, 3), true, false);
   c.LineTo(new Point(10, 4.5), true, false);
   c.LineTo(new Point(13, 12), true, false);
  }
  g.Freeze();
  return g;
 }

 static Dictionary<AgentRole, StreamGeometry> BuildRoleIcons() => new()
 {
  // Duelist: sharp starburst chevron
  [AgentRole.Duelist] = Poly(true, true, (0, -4.5), (1.6, -1.2), (4.5, 0), (1.6, 1.2), (0, 4.5), (-1.6, 1.2), (-4.5, 0), (-1.6, -1.2)),
  // Initiator: forward bolt arrow
  [AgentRole.Initiator] = Poly(true, true, (-4, -3.5), (4.5, 0), (-4, 3.5), (-1.8, 0)),
  // Controller: tactical sphere diamond
  [AgentRole.Controller] = Poly(true, true, (0, -4.5), (4.5, 0), (0, 4.5), (-4.5, 0)),
  // Sentinel: compact shield crest
  [AgentRole.Sentinel] = Poly(true, true, (0, -4.5), (3.8, -2.8), (3.8, 0.8), (0, 4.5), (-3.8, 0.8), (-3.8, -2.8))
 };

 static Dictionary<AbilityGlyph, StreamGeometry> BuildAbilityIcons()
 {
  static StreamGeometry S(Action<StreamGeometryContext> draw)
  {
   var g = new StreamGeometry();
   using (var c = g.Open()) draw(c);
   g.Freeze();
   return g;
  }

  return new()
  {
   [AbilityGlyph.Smoke] = S(c =>
   {
    c.BeginFigure(new Point(-10, 6), true, true);
    c.LineTo(new Point(-12, 0), true, false);
    c.LineTo(new Point(-6, -7), true, false);
    c.LineTo(new Point(2, -9), true, false);
    c.LineTo(new Point(10, -4), true, false);
    c.LineTo(new Point(12, 3), true, false);
    c.LineTo(new Point(8, 7), true, false);
    c.LineTo(new Point(-10, 6), true, false);
   }),
   [AbilityGlyph.Flash] = S(c =>
   {
    c.BeginFigure(new Point(0, -12), true, true);
    c.LineTo(new Point(3, -3), true, false);
    c.LineTo(new Point(12, 0), true, false);
    c.LineTo(new Point(3, 3), true, false);
    c.LineTo(new Point(0, 12), true, false);
    c.LineTo(new Point(-3, 3), true, false);
    c.LineTo(new Point(-12, 0), true, false);
    c.LineTo(new Point(-3, -3), true, false);
   }),
   [AbilityGlyph.Dash] = S(c =>
   {
    c.BeginFigure(new Point(-12, -8), false, false);
    c.LineTo(new Point(-2, 0), true, false);
    c.LineTo(new Point(-12, 8), true, false);
    c.BeginFigure(new Point(-2, -9), false, false);
    c.LineTo(new Point(11, 0), true, false);
    c.LineTo(new Point(-2, 9), true, false);
   }),
   [AbilityGlyph.Updraft] = S(c =>
   {
    c.BeginFigure(new Point(-9, 9), false, false);
    c.LineTo(new Point(0, 1), true, false);
    c.LineTo(new Point(9, 9), true, false);
    c.BeginFigure(new Point(-9, 1), false, false);
    c.LineTo(new Point(0, -9), true, false);
    c.LineTo(new Point(9, 1), true, false);
   }),
   [AbilityGlyph.Heal] = S(c =>
   {
    c.BeginFigure(new Point(-3, -10), true, true);
    c.LineTo(new Point(3, -10), true, false);
    c.LineTo(new Point(3, -3), true, false);
    c.LineTo(new Point(10, -3), true, false);
    c.LineTo(new Point(10, 3), true, false);
    c.LineTo(new Point(3, 3), true, false);
    c.LineTo(new Point(3, 10), true, false);
    c.LineTo(new Point(-3, 10), true, false);
    c.LineTo(new Point(-3, 3), true, false);
    c.LineTo(new Point(-10, 3), true, false);
    c.LineTo(new Point(-10, -3), true, false);
    c.LineTo(new Point(-3, -3), true, false);
   }),
   [AbilityGlyph.Shield] = Poly(true, true, (0, -11), (10, -7), (9, 2), (0, 11), (-9, 2), (-10, -7)),
   [AbilityGlyph.Recon] = S(c =>
   {
    c.BeginFigure(new Point(-11, 0), false, false);
    c.LineTo(new Point(11, 0), true, false);
    c.BeginFigure(new Point(0, -11), false, false);
    c.LineTo(new Point(0, 11), true, false);
    c.BeginFigure(new Point(0, -7), false, true);
    c.LineTo(new Point(7, 0), true, false);
    c.LineTo(new Point(0, 7), true, false);
    c.LineTo(new Point(-7, 0), true, false);
   }),
   [AbilityGlyph.Bolt] = Poly(true, true, (2, -12), (-8, 1), (-1, 1), (-3, 12), (9, -1), (2, -1)),
   [AbilityGlyph.Molly] = S(c =>
   {
    c.BeginFigure(new Point(0, -11), true, true);
    c.LineTo(new Point(7, -3), true, false);
    c.LineTo(new Point(10, 5), true, false);
    c.LineTo(new Point(4, 10), true, false);
    c.LineTo(new Point(-4, 10), true, false);
    c.LineTo(new Point(-10, 5), true, false);
    c.LineTo(new Point(-7, -3), true, false);
   }),
   [AbilityGlyph.Wall] = S(c =>
   {
    c.BeginFigure(new Point(-12, -7), true, true);
    c.LineTo(new Point(-5, -7), true, false);
    c.LineTo(new Point(-5, 8), true, false);
    c.LineTo(new Point(-12, 8), true, false);
    c.BeginFigure(new Point(-3, -9), true, true);
    c.LineTo(new Point(3, -9), true, false);
    c.LineTo(new Point(3, 8), true, false);
    c.LineTo(new Point(-3, 8), true, false);
    c.BeginFigure(new Point(5, -7), true, true);
    c.LineTo(new Point(12, -7), true, false);
    c.LineTo(new Point(12, 8), true, false);
    c.LineTo(new Point(5, 8), true, false);
   }),
   [AbilityGlyph.Trap] = S(c =>
   {
    c.BeginFigure(new Point(-10, 0), false, false);
    c.LineTo(new Point(10, 0), true, false);
    c.BeginFigure(new Point(-7, -7), true, true);
    c.LineTo(new Point(-3, -7), true, false);
    c.LineTo(new Point(-3, 7), true, false);
    c.LineTo(new Point(-7, 7), true, false);
    c.BeginFigure(new Point(3, -7), true, true);
    c.LineTo(new Point(7, -7), true, false);
    c.LineTo(new Point(7, 7), true, false);
    c.LineTo(new Point(3, 7), true, false);
   }),
   [AbilityGlyph.Drone] = S(c =>
   {
    c.BeginFigure(new Point(-12, -4), true, true);
    c.LineTo(new Point(0, -10), true, false);
    c.LineTo(new Point(12, -4), true, false);
    c.LineTo(new Point(5, 2), true, false);
    c.LineTo(new Point(0, 9), true, false);
    c.LineTo(new Point(-5, 2), true, false);
   }),
   [AbilityGlyph.Eye] = S(c =>
   {
    c.BeginFigure(new Point(-12, 0), false, true);
    c.LineTo(new Point(-5, -7), true, false);
    c.LineTo(new Point(5, -7), true, false);
    c.LineTo(new Point(12, 0), true, false);
    c.LineTo(new Point(5, 7), true, false);
    c.LineTo(new Point(-5, 7), true, false);
    c.BeginFigure(new Point(0, -3.5), true, true);
    c.LineTo(new Point(3.5, 0), true, false);
    c.LineTo(new Point(0, 3.5), true, false);
    c.LineTo(new Point(-3.5, 0), true, false);
   }),
   [AbilityGlyph.Ghost] = Poly(true, true, (0, -11), (8, -4), (8, 9), (3, 5), (0, 9), (-3, 5), (-8, 9), (-8, -4)),
   [AbilityGlyph.Orb] = Poly(true, true, (0, -10), (7, -7), (10, 0), (7, 7), (0, 10), (-7, 7), (-10, 0), (-7, -7)),
   [AbilityGlyph.Wave] = S(c =>
   {
    c.BeginFigure(new Point(-12, 4), false, false);
    c.LineTo(new Point(-4, -5), true, false);
    c.LineTo(new Point(4, 5), true, false);
    c.LineTo(new Point(12, -4), true, false);
    c.BeginFigure(new Point(-10, 9), false, false);
    c.LineTo(new Point(-3, 2), true, false);
    c.LineTo(new Point(4, 9), true, false);
    c.LineTo(new Point(11, 2), true, false);
   }),
   [AbilityGlyph.Blast] = S(c =>
   {
    c.BeginFigure(new Point(-9, -9), true, true);
    c.LineTo(new Point(0, -4), true, false);
    c.LineTo(new Point(9, -9), true, false);
    c.LineTo(new Point(4, 0), true, false);
    c.LineTo(new Point(9, 9), true, false);
    c.LineTo(new Point(0, 4), true, false);
    c.LineTo(new Point(-9, 9), true, false);
    c.LineTo(new Point(-4, 0), true, false);
   }),
   [AbilityGlyph.Blades] = S(c =>
   {
    for (var i = -1; i <= 1; i++)
    {
     var ox = i * 7.5;
     var oy = i == 0 ? -12.0 : -9.0;
     c.BeginFigure(new Point(ox, oy), true, true);
     c.LineTo(new Point(ox + 2.6, 5), true, false);
     c.LineTo(new Point(ox, 10), true, false);
     c.LineTo(new Point(ox - 2.6, 5), true, false);
    }
   }),
   [AbilityGlyph.Beam] = S(c =>
   {
    c.BeginFigure(new Point(-13, -3.5), true, true);
    c.LineTo(new Point(6, -3.5), true, false);
    c.LineTo(new Point(13, 0), true, false);
    c.LineTo(new Point(6, 3.5), true, false);
    c.LineTo(new Point(-13, 3.5), true, false);
    c.BeginFigure(new Point(-8, -9), false, false);
    c.LineTo(new Point(10, -9), true, false);
    c.BeginFigure(new Point(-8, 9), false, false);
    c.LineTo(new Point(10, 9), true, false);
   }),
   [AbilityGlyph.Crown] = Poly(true, true, (-11, 8), (-12, -5), (-5, 1), (0, -10), (5, 1), (12, -5), (11, 8)),
   [AbilityGlyph.Halo] = S(c =>
   {
    c.BeginFigure(new Point(0, -11), false, true);
    c.LineTo(new Point(10, -5), true, false);
    c.LineTo(new Point(10, 5), true, false);
    c.LineTo(new Point(0, 11), true, false);
    c.LineTo(new Point(-10, 5), true, false);
    c.LineTo(new Point(-10, -5), true, false);
    c.BeginFigure(new Point(0, -5), true, true);
    c.LineTo(new Point(4, 0), true, false);
    c.LineTo(new Point(0, 5), true, false);
    c.LineTo(new Point(-4, 0), true, false);
   }),
   [AbilityGlyph.Phoenix] = S(c =>
   {
    c.BeginFigure(new Point(0, -10), true, true);
    c.LineTo(new Point(12, -5), true, false);
    c.LineTo(new Point(6, 4), true, false);
    c.LineTo(new Point(0, 10), true, false);
    c.LineTo(new Point(-6, 4), true, false);
    c.LineTo(new Point(-12, -5), true, false);
   }),
   [AbilityGlyph.Arena] = S(c =>
   {
    c.BeginFigure(new Point(0, -12), false, true);
    c.LineTo(new Point(12, 0), true, false);
    c.LineTo(new Point(0, 12), true, false);
    c.LineTo(new Point(-12, 0), true, false);
    c.BeginFigure(new Point(0, -6), true, true);
    c.LineTo(new Point(6, 0), true, false);
    c.LineTo(new Point(0, 6), true, false);
    c.LineTo(new Point(-6, 0), true, false);
   }),
   [AbilityGlyph.UltStar] = S(c =>
   {
    c.BeginFigure(new Point(0, -12), true, true);
    c.LineTo(new Point(3.5, -3.5), true, false);
    c.LineTo(new Point(12, 0), true, false);
    c.LineTo(new Point(3.5, 3.5), true, false);
    c.LineTo(new Point(0, 12), true, false);
    c.LineTo(new Point(-3.5, 3.5), true, false);
    c.LineTo(new Point(-12, 0), true, false);
    c.LineTo(new Point(-3.5, -3.5), true, false);
   })
  };
 }

 static AgentVisual GetAgentVisual(string codename, string displayName)
 {
  if (!string.IsNullOrWhiteSpace(codename) && AgentCatalog.TryGetValue(codename, out var v)) return v;
  if (!string.IsNullOrWhiteSpace(displayName) && AgentCatalog.TryGetValue(displayName, out var v2)) return v2;
  var fallbackName = string.IsNullOrWhiteSpace(displayName) ? codename : displayName;
  if (string.IsNullOrWhiteSpace(fallbackName)) return DefaultAgentVisual;
  var shortName = fallbackName.Length <= 7 ? fallbackName.ToUpperInvariant() : fallbackName[..6].ToUpperInvariant();
  return DefaultAgentVisual with { ShortName = shortName };
 }

 static Dictionary<string, AgentVisual> BuildAgentCatalog()
 {
  var map = new Dictionary<string, AgentVisual>(StringComparer.OrdinalIgnoreCase);
  void Add(string codename, string displayName, string shortName, AgentRole role, uint colorRgb, int ultCost,
   int[] charges, AbilityGlyph[] glyphs, string[] slotNames)
  {
   var accent = Solid(0xFF000000u | colorRgb);
   var tint = Grad(0x38000000u | colorRgb, 0x05000000u | colorRgb);
   var vis = new AgentVisual(shortName, role, accent, tint, ultCost, charges, glyphs, slotNames);
   map[codename] = vis;
   map[displayName] = vis;
  }

  Add("Wushu", "Jett", "JETT", AgentRole.Duelist, 0x6BD6FF, 8, [2, 1, 1],
   [AbilityGlyph.Smoke, AbilityGlyph.Updraft, AbilityGlyph.Dash, AbilityGlyph.Blades],
   ["CLOUDBURST", "UPDRAFT", "TAILWIND", "BLADE STORM"]);
  Add("Vampire", "Reyna", "REYNA", AgentRole.Duelist, 0xC85CFF, 6, [2, 2, 2],
   [AbilityGlyph.Eye, AbilityGlyph.Heal, AbilityGlyph.Ghost, AbilityGlyph.Crown],
   ["LEER", "DEVOUR", "DISMISS", "EMPRESS"]);
  Add("Hunter", "Sova", "SOVA", AgentRole.Initiator, 0x4EA4FF, 8, [1, 2, 1],
   [AbilityGlyph.Drone, AbilityGlyph.Bolt, AbilityGlyph.Recon, AbilityGlyph.Beam],
   ["OWL DRONE", "SHOCK BOLT", "RECON BOLT", "HUNTER'S FURY"]);
  Add("Sequoia", "Iso", "ISO", AgentRole.Duelist, 0x8B74FF, 7, [1, 1, 1],
   [AbilityGlyph.Wall, AbilityGlyph.Bolt, AbilityGlyph.Shield, AbilityGlyph.Arena],
   ["CONTINGENCY", "UNDERCUT", "DOUBLE TAP", "KILL CONTRACT"]);
  Add("Thorne", "Sage", "SAGE", AgentRole.Sentinel, 0x4AE0B8, 8, [1, 2, 1],
   [AbilityGlyph.Wall, AbilityGlyph.Orb, AbilityGlyph.Heal, AbilityGlyph.Halo],
   ["BARRIER ORB", "SLOW ORB", "HEALING ORB", "RESURRECTION"]);
  Add("AggroBot", "Gekko", "GEKKO", AgentRole.Initiator, 0x9BE848, 8, [1, 1, 1],
   [AbilityGlyph.Molly, AbilityGlyph.Dash, AbilityGlyph.Flash, AbilityGlyph.Wave],
   ["MOSH PIT", "WINGMAN", "DIZZY", "THRASH"]);
  Add("Smonk", "Clove", "CLOVE", AgentRole.Controller, 0xE872CE, 8, [1, 1, 2],
   [AbilityGlyph.Heal, AbilityGlyph.Orb, AbilityGlyph.Smoke, AbilityGlyph.Phoenix],
   ["PICK-ME-UP", "MEDDLE", "RUSE", "NOT DEAD YET"]);
  Add("Wraith", "Omen", "OMEN", AgentRole.Controller, 0x7078E0, 7, [2, 1, 2],
   [AbilityGlyph.Dash, AbilityGlyph.Eye, AbilityGlyph.Smoke, AbilityGlyph.Ghost],
   ["SHROUDED STEP", "PARANOIA", "DARK COVER", "FROM THE SHADOWS"]);
  Add("Iris", "Miks", "MIKS", AgentRole.Controller, 0x58D8E8, 7, [1, 1, 2],
   [AbilityGlyph.Wave, AbilityGlyph.Bolt, AbilityGlyph.Smoke, AbilityGlyph.UltStar],
   ["THUMPER", "HARMONIZE", "SMOKE", "SONIC WAVE"]);
  Add("Clay", "Raze", "RAZE", AgentRole.Duelist, 0xF58438, 8, [1, 2, 1],
   [AbilityGlyph.Drone, AbilityGlyph.Blast, AbilityGlyph.Molly, AbilityGlyph.Beam],
   ["BOOM BOT", "BLAST PACK", "PAINT SHELLS", "SHOWSTOPPER"]);
  Add("Grenadier", "KAY/O", "KAY/O", AgentRole.Initiator, 0x52B8F5, 8, [1, 2, 1],
   [AbilityGlyph.Molly, AbilityGlyph.Flash, AbilityGlyph.Recon, AbilityGlyph.Crown],
   ["FRAG/MENT", "FLASH/DRIVE", "ZERO/POINT", "NULL/CMD"]);
  Add("Guide", "Skye", "SKYE", AgentRole.Initiator, 0x5CD682, 8, [1, 1, 2],
   [AbilityGlyph.Heal, AbilityGlyph.Drone, AbilityGlyph.Flash, AbilityGlyph.Recon],
   ["REGROWTH", "TRAILBLAZER", "GUIDING LIGHT", "SEEKERS"]);
  Add("Cable", "Deadlock", "DEADLOCK", AgentRole.Sentinel, 0x8AB6D6, 7, [1, 2, 1],
   [AbilityGlyph.Orb, AbilityGlyph.Trap, AbilityGlyph.Wall, AbilityGlyph.Beam],
   ["GRAVNET", "SONIC SENSOR", "BARRIER MESH", "ANNIHILATION"]);
  Add("Deadeye", "Chamber", "CHAMBER", AgentRole.Sentinel, 0xEBBF4E, 8, [1, 4, 1],
   [AbilityGlyph.Trap, AbilityGlyph.Bolt, AbilityGlyph.Dash, AbilityGlyph.Blades],
   ["TRADEMARK", "HEADHUNTER", "RENDEZVOUS", "TOUR DE FORCE"]);
  Add("BountyHunter", "Fade", "FADE", AgentRole.Initiator, 0x6E87B8, 8, [2, 1, 1],
   [AbilityGlyph.Drone, AbilityGlyph.Orb, AbilityGlyph.Eye, AbilityGlyph.Wave],
   ["PROWLER", "SEIZE", "HAUNT", "NIGHTFALL"]);
  Add("Pandemic", "Viper", "VIPER", AgentRole.Controller, 0x3BD66B, 9, [1, 1, 1],
   [AbilityGlyph.Molly, AbilityGlyph.Smoke, AbilityGlyph.Wall, AbilityGlyph.Smoke],
   ["SNAKE BITE", "POISON CLOUD", "TOXIC SCREEN", "VIPER'S PIT"]);
  Add("Gumshoe", "Cypher", "CYPHER", AgentRole.Sentinel, 0x78C4D8, 6, [2, 2, 1],
   [AbilityGlyph.Trap, AbilityGlyph.Smoke, AbilityGlyph.Eye, AbilityGlyph.Recon],
   ["TRAPWIRE", "CYBER CAGE", "SPYCAM", "NEURAL THEFT"]);
  Add("Sarge", "Brimstone", "BRIM", AgentRole.Controller, 0xE57040, 8, [1, 1, 3],
   [AbilityGlyph.Wave, AbilityGlyph.Molly, AbilityGlyph.Smoke, AbilityGlyph.Beam],
   ["STIM BEACON", "INCENDIARY", "SKY SMOKE", "ORBITAL STRIKE"]);
  Add("Stealth", "Yoru", "YORU", AgentRole.Duelist, 0x4882FF, 8, [1, 2, 2],
   [AbilityGlyph.Ghost, AbilityGlyph.Flash, AbilityGlyph.Dash, AbilityGlyph.Crown],
   ["FAKEOUT", "BLINDSIDE", "GATECRASH", "DIMENSIONAL DRIFT"]);
  Add("Rift", "Astra", "ASTRA", AgentRole.Controller, 0x9E68F5, 7, [1, 1, 2],
   [AbilityGlyph.Orb, AbilityGlyph.Flash, AbilityGlyph.Smoke, AbilityGlyph.Wall],
   ["GRAVITY WELL", "NOVA PULSE", "NEBULA", "COSMIC DIVIDE"]);
  Add("Sprinter", "Neon", "NEON", AgentRole.Duelist, 0x3CE8FF, 8, [1, 1, 1],
   [AbilityGlyph.Wall, AbilityGlyph.Bolt, AbilityGlyph.Dash, AbilityGlyph.Beam],
   ["FAST LANE", "RELAY BOLT", "HIGH GEAR", "OVERDRIVE"]);
  Add("Mage", "Harbor", "HARBOR", AgentRole.Controller, 0x38C6B8, 7, [1, 1, 1],
   [AbilityGlyph.Wave, AbilityGlyph.Shield, AbilityGlyph.Wall, AbilityGlyph.Wave],
   ["CASCADE", "COVE", "HIGH TIDE", "RECKONING"]);
  Add("Nox", "Vyse", "VYSE", AgentRole.Sentinel, 0xC488B8, 8, [2, 1, 1],
   [AbilityGlyph.Trap, AbilityGlyph.Wall, AbilityGlyph.Flash, AbilityGlyph.UltStar],
   ["RAZORVINE", "SHEAR", "ARC ROSE", "STEEL GARDEN"]);
  Add("Cashew", "Tejo", "TEJO", AgentRole.Initiator, 0xE8A848, 9, [1, 1, 2],
   [AbilityGlyph.Drone, AbilityGlyph.Blast, AbilityGlyph.Molly, AbilityGlyph.Beam],
   ["STEALTH DRONE", "SPECIAL DELIVERY", "GUIDED SALVO", "ARMAGEDDON"]);
  Add("Terra", "Waylay", "WAYLAY", AgentRole.Duelist, 0x64E4D0, 8, [1, 1, 1],
   [AbilityGlyph.Orb, AbilityGlyph.Dash, AbilityGlyph.Updraft, AbilityGlyph.Wave],
   ["SATURATE", "LIGHTSPEED", "REFRACT", "CONVERGENT PATHS"]);
  Add("Pine", "Veto", "VETO", AgentRole.Sentinel, 0x62C88C, 7, [1, 1, 1],
   [AbilityGlyph.Trap, AbilityGlyph.Wall, AbilityGlyph.Shield, AbilityGlyph.UltStar],
   ["ABILITY C", "ABILITY Q", "SIGNATURE", "ULTIMATE"]);
  Add("Paprika", "Hush", "HUSH", AgentRole.Controller, 0xE56B6F, 7, [1, 1, 1],
   [AbilityGlyph.Smoke, AbilityGlyph.Flash, AbilityGlyph.Recon, AbilityGlyph.UltStar],
   ["ABILITY C", "ABILITY Q", "SIGNATURE", "ULTIMATE"]);
  return map;
 }
}
